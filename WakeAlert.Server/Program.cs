using System.Text.Json.Serialization;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using WakeAlert.Server.Models;
using WakeAlert.Server.Services;
using WakeAlert.Server.Workers;

var builder = WebApplication.CreateBuilder(args);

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
builder.Services.AddSingleton<MarketAlertEngine>();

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

builder.Services.AddHostedService<BinanceMarketWorker>();
builder.Services.AddHostedService<BybitMarketWorker>();
builder.Services.AddHostedService<WhaleWalletWorker>();

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

// 1. Живой статус сервера (цены и стакан по всем активным биржам и рынкам)
app.MapGet("/api/status", (MarketAlertEngine engine) => Results.Ok(new
{
    Status = "Running",
    ServerTimeUtc = DateTime.UtcNow,
    FirebaseReady = FirebaseApp.DefaultInstance is not null,
    LastPrices = engine.LastPrices,
    Top20DepthUsd = engine.LastDepthUsd
}));

// 2. Регистрация телефона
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

    var tokenPreview = device.FcmToken.Length > 14 ? device.FcmToken[..14] + "..." : device.FcmToken;
    logger.LogInformation("Device registered: {DeviceId} | IsPro={IsPro} | Token={Token}",
        device.DeviceId, device.IsPro, tokenPreview);

    return Results.Ok(device);
});

// 3. Список облачных правил устройства
app.MapGet("/api/rules/{deviceId}", async (string deviceId, ServerDatabase db) =>
    Results.Ok(await db.GetRulesByDeviceAsync(deviceId)));

// 4. Создание облачного правила (Binance / Bybit, Spot / Futures, Whale)
app.MapPost("/api/rules", async (
    CreateCloudRuleRequest req,
    ServerDatabase db,
    MarketAlertEngine engine) =>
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

    if (req.AlertType != CloudAlertType.WhaleWalletMove &&
        req.Exchange is not (CryptoExchange.Binance or CryptoExchange.Bybit))
    {
        return Results.BadRequest(new { Error = $"Exchange {req.Exchange} is coming soon. Supported now: Binance, Bybit." });
    }

    if (req.AlertType == CloudAlertType.WhaleWalletMove && string.IsNullOrWhiteSpace(req.WalletAddress))
        return Results.BadRequest(new { Error = "WalletAddress is required for WhaleWalletMove" });

    var normalizedSymbol = MarketAlertEngine.NormalizeSymbol(
        string.IsNullOrWhiteSpace(req.Symbol) ? "BTCUSDT" : req.Symbol);

    var rule = new CloudAlertRule
    {
        DeviceId = req.DeviceId.Trim(),
        Name = string.IsNullOrWhiteSpace(req.Name)
            ? $"{req.Exchange} {req.Market} {normalizedSymbol}"
            : req.Name.Trim(),
        AlertType = req.AlertType,
        Exchange = req.Exchange,
        Market = req.Market,
        Symbol = normalizedSymbol,
        TargetValue = req.TargetValue,
        WindowMinutes = Math.Clamp(req.WindowMinutes, 1, 60),
        WalletAddress = req.WalletAddress?.Trim() ?? string.Empty,
        CooldownSeconds = Math.Max(10, req.CooldownSeconds),
        IsEnabled = true
    };

    await db.CreateRuleAsync(rule);
    await engine.NotifyRulesChangedAsync();

    return Results.Created($"/api/rules/{rule.Id}", rule);
});

// 5. Удаление правила
app.MapDelete("/api/rules/{id:int}", async (int id, ServerDatabase db, MarketAlertEngine engine) =>
{
    var deleted = await db.DeleteRuleAsync(id);
    if (!deleted) return Results.NotFound();

    await engine.NotifyRulesChangedAsync();
    return Results.NoContent();
});

// 6. Лог сработавших тревог
app.MapGet("/api/events/{deviceId}", async (string deviceId, ServerDatabase db) =>
    Results.Ok(await db.GetRecentEventsAsync(deviceId)));

// 7. Включение / отключение правила
app.MapPost("/api/rules/{id:int}/enabled/{isEnabled:bool}", async (
    int id,
    bool isEnabled,
    ServerDatabase db,
    MarketAlertEngine engine,
    ILogger<Program> logger) =>
{
    var updated = await db.SetRuleEnabledAsync(id, isEnabled);
    if (!updated) return Results.NotFound();

    logger.LogInformation("Rule #{RuleId} set IsEnabled={IsEnabled}", id, isEnabled);
    await engine.NotifyRulesChangedAsync();
    return Results.NoContent();
});

// 8. Тестовый пуш через Firebase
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