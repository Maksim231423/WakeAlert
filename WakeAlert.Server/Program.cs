using System.Text.Json.Serialization;
using WakeAlert.Server.Models;
using WakeAlert.Server.Services;
using WakeAlert.Server.Workers;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;

var builder = WebApplication.CreateBuilder(args);

// Принимаем и отдаём enum строками (PriceAbove, OrderBookWallUsd, WhaleWalletMove и т.д.)
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o =>
    o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var firebaseKeyPath = Path.Combine(builder.Environment.ContentRootPath, "firebase-adminsdk.json");
if (!File.Exists(firebaseKeyPath))
    firebaseKeyPath = Path.Combine(AppContext.BaseDirectory, "firebase-adminsdk.json");

if (File.Exists(firebaseKeyPath) && FirebaseApp.DefaultInstance is null)
{
    FirebaseApp.Create(new AppOptions
    {
        Credential = GoogleCredential.FromFile(firebaseKeyPath)
    });
}

builder.Services.AddSingleton<ServerDatabase>();
builder.Services.AddSingleton<IAlertDispatcher, FcmAlertDispatcher>();

builder.Services.AddHttpClient("Mempool", client =>
{
    client.BaseAddress = new Uri("https://mempool.space/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("WakeAlertServer/1.0");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient("BlockchainRpc", client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("WakeAlertServer/1.0");
    client.Timeout = TimeSpan.FromSeconds(15);
});

// Регистрируем BinanceMarketWorker так, чтобы и API мог его дёрнуть для мгновенной подписки на новую монету
builder.Services.AddSingleton<BinanceMarketWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BinanceMarketWorker>());
builder.Services.AddHostedService<WhaleWalletWorker>();

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

// 1. Живой статус сервера (текущие цены Binance и объём стакана)
app.MapGet("/api/status", (BinanceMarketWorker binance) => Results.Ok(new
{
    Status = "Running",
    ServerTimeUtc = DateTime.UtcNow,
    BinanceLastPrices = binance.LastPrices,
    BinanceTop20DepthUsd = binance.LastDepthUsd,
    FirebaseReady = FirebaseApp.DefaultInstance is not null
}));

// 2. Регистрация телефона (DeviceId + FCM-токен + статус Pro)
app.MapPost("/api/devices/register", async (
    RegisterDeviceRequest req,
    ServerDatabase db,
    ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(req.DeviceId))
        return Results.BadRequest(new { Error = "DeviceId is required" });

    var device = new DeviceRegistration
    {
        DeviceId = req.DeviceId.Trim(),
        FcmToken = req.FcmToken?.Trim() ?? string.Empty,
        Platform = req.Platform,
        IsPro = req.IsPro
    };

    await db.UpsertDeviceAsync(device);

    var tokenPreview = device.FcmToken.Length > 14
        ? device.FcmToken[..14] + "..."
        : device.FcmToken;
    logger.LogInformation("Device registered: {DeviceId} | IsPro={IsPro} | Token={Token}",
        device.DeviceId, device.IsPro, tokenPreview);

    return Results.Ok(device);
});

// 3. Список облачных правил устройства
app.MapGet("/api/rules/{deviceId}", async (string deviceId, ServerDatabase db) =>
{
    var rules = await db.GetRulesByDeviceAsync(deviceId);
    return Results.Ok(rules);
});

// 4. Создание облачного правила (цена / памп / стакан / китовый кошелёк)
app.MapPost("/api/rules", async (
    CreateCloudRuleRequest req,
    ServerDatabase db,
    BinanceMarketWorker binance) =>
{
    if (string.IsNullOrWhiteSpace(req.DeviceId))
        return Results.BadRequest(new { Error = "DeviceId is required" });

    bool isProFeature = req.AlertType is not (CloudAlertType.PriceAbove or CloudAlertType.PriceBelow);
    var device = await db.GetDeviceAsync(req.DeviceId.Trim());

    if (isProFeature && (device is null || !device.IsPro))
    {
        return Results.Problem(
            title: "WakeAlert Pro required",
            detail: $"{req.AlertType} requires WakeAlert Pro. Only PriceAbove and PriceBelow are available on Free.",
            statusCode: StatusCodes.Status402PaymentRequired);
    }

    if (req.AlertType == CloudAlertType.WhaleWalletMove && string.IsNullOrWhiteSpace(req.WalletAddress))
        return Results.BadRequest(new { Error = "WalletAddress is required for WhaleWalletMove" });

    var normalizedSymbol = (req.Symbol ?? "BTCUSDT").Trim().Replace("/", "").ToUpperInvariant();

    var rule = new CloudAlertRule
    {
        DeviceId = req.DeviceId.Trim(),
        Name = string.IsNullOrWhiteSpace(req.Name)
            ? $"{req.AlertType}: {(req.AlertType == CloudAlertType.WhaleWalletMove ? req.WalletAddress : normalizedSymbol)}"
            : req.Name.Trim(),
        AlertType = req.AlertType,
        Symbol = normalizedSymbol,
        TargetValue = req.TargetValue,
        WindowMinutes = Math.Clamp(req.WindowMinutes, 1, 60),
        WalletAddress = req.WalletAddress?.Trim() ?? string.Empty,
        CooldownSeconds = Math.Max(10, req.CooldownSeconds),
        IsEnabled = true
    };

    await db.CreateRuleAsync(rule);
    binance.NotifyRulesChanged();

    return Results.Created($"/api/rules/{rule.Id}", rule);
});

// 5. Удаление правила
app.MapDelete("/api/rules/{id:int}", async (int id, ServerDatabase db, BinanceMarketWorker binance) =>
{
    var deleted = await db.DeleteRuleAsync(id);
    if (!deleted) return Results.NotFound();

    binance.NotifyRulesChanged();
    return Results.NoContent();
});

// 6. Лог сработавших тревог (для проверки до подключения FCM)
app.MapGet("/api/events/{deviceId}", async (string deviceId, ServerDatabase db) =>
{
    var events = await db.GetRecentEventsAsync(deviceId);
    return Results.Ok(events);
});

// 7. Включение / отключение правила (для тестирования без удаления)
app.MapPatch("/api/rules/{id:int}/enabled/{isEnabled:bool}", async (
    int id,
    bool isEnabled,
    ServerDatabase db,
    BinanceMarketWorker binance) =>
{
    var updated = await db.SetRuleEnabledAsync(id, isEnabled);
    if (!updated) return Results.NotFound();

    binance.NotifyRulesChanged();
    return Results.NoContent();
});

// 8. Мгновенный тестовый пуш-тревога на телефон через Firebase
app.MapPost("/api/devices/{deviceId}/test-push", async (
    string deviceId,
    IAlertDispatcher dispatcher,
    CancellationToken ct) =>
{
    var (sent, info) = await dispatcher.SendTestPushAsync(
        deviceId.Trim(),
        "BTC/USDT ≥ $100,000",
        "Cloud FCM push test — Doze & DND breakthrough",
        ct);

    return sent
        ? Results.Ok(new { Sent = true, Info = info })
        : Results.BadRequest(new { Sent = false, Error = info });
});

app.Run();