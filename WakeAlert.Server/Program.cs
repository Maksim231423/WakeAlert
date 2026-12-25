using System.Text.Json;
using System.Text.Json.Serialization;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using WakeAlert.Server.Models;
using WakeAlert.Server.Services;
using WakeAlert.Server.Workers;
using Microsoft.AspNetCore.HttpOverrides;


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
builder.Services.AddSingleton<BillingStore>();
builder.Services.AddSingleton<CryptoPayClient>();
builder.Services.AddSingleton<BillingService>();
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
builder.Services.AddHttpClient("CryptoPay", client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("WakeAlertServer/1.0");
    client.Timeout = TimeSpan.FromSeconds(20);
});

builder.Services.AddHttpClient("ExchangeRest", client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("WakeAlertServer/1.0");
    client.Timeout = TimeSpan.FromSeconds(10);
});

builder.Services.AddHostedService<BinanceMarketWorker>();
builder.Services.AddHostedService<BybitMarketWorker>();
builder.Services.AddHostedService<WhaleWalletWorker>();
builder.Services.AddHostedService<DeepOrderBookWorker>();

var app = builder.Build();

app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// 1. Живой статус сервера
app.MapGet("/api/status", (MarketAlertEngine engine, CryptoPayClient cryptoPay) => Results.Ok(new
{
    Status = "Running",
    ServerTimeUtc = DateTime.UtcNow,
    FirebaseReady = FirebaseApp.DefaultInstance is not null,
    CryptoPayReady = cryptoPay.IsConfigured,
    CryptoPayTestnet = cryptoPay.UseTestnet,
    LastPrices = engine.LastPrices,
    Top20DepthUsd = engine.LastDepthUsd
}));

// 2. Регистрация телефона (PRO-статус берётся с сервера, а не на слово от клиента)
app.MapPost("/api/devices/register", async (
    RegisterDeviceRequest req,
    ServerDatabase db,
    BillingService billing,
    ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(req.DeviceId))
        return Results.BadRequest(new { Error = "DeviceId is required" });

    var deviceId = req.DeviceId.Trim();
    bool serverIsPro = await billing.IsDeviceProAsync(deviceId);

    var device = new DeviceRegistration
    {
        DeviceId = deviceId,
        FcmToken = req.FcmToken?.Trim() ?? string.Empty,
        Platform = req.Platform,
        IsPro = serverIsPro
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

// 4. Создание облачного правила с серверной проверкой PRO и лимитов
app.MapPost("/api/rules", async (
    CreateCloudRuleRequest req,
    ServerDatabase db,
    BillingService billing,
    MarketAlertEngine engine) =>
{
    if (string.IsNullOrWhiteSpace(req.DeviceId))
        return Results.BadRequest(new { Error = "DeviceId is required" });

    var deviceId = req.DeviceId.Trim();
    bool isPro = await billing.IsDeviceProAsync(deviceId);

    bool isProFeature = req.AlertType is not (CloudAlertType.PriceAbove or CloudAlertType.PriceBelow);
    if (isProFeature && !isPro)
    {
        return Results.Problem(
            title: "WakeAlert PRO required",
            detail: $"{req.AlertType} requires WakeAlert PRO. Only PriceAbove and PriceBelow are available on Free.",
            statusCode: StatusCodes.Status402PaymentRequired);
    }

    var existingRules = await db.GetRulesByDeviceAsync(deviceId);
    int maxTotal = isPro ? 15 : 3;
    int maxActive = isPro ? 15 : 1;

    if (existingRules.Count >= maxTotal)
    {
        return Results.Problem(
            title: "Alert slots limit reached",
            detail: $"Your plan allows up to {maxTotal} saved alerts.",
            statusCode: StatusCodes.Status402PaymentRequired);
    }

    if (existingRules.Count(r => r.IsEnabled) >= maxActive)
    {
        return Results.Problem(
            title: "Active alerts limit reached",
            detail: $"Your plan allows up to {maxActive} active alert(s) simultaneously.",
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

    var effectiveMarket = req.AlertType == CloudAlertType.Liquidation
        ? MarketType.Futures
        : req.Market;

    var rule = new CloudAlertRule
    {
        DeviceId = deviceId,
        Name = string.IsNullOrWhiteSpace(req.Name)
            ? $"{req.Exchange} {effectiveMarket} {normalizedSymbol}"
            : req.Name.Trim(),
        AlertType = req.AlertType,
        Exchange = req.Exchange,
        Market = effectiveMarket,
        SideFilter = req.SideFilter,
        Symbol = normalizedSymbol,
        TargetValue = req.TargetValue,
        TargetPrice = Math.Max(0, req.TargetPrice),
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

// ============================================================
// БИЛЛИНГ: CRYPTO PAY API (@CryptoBot) + КЛЮЧ ВОССТАНОВЛЕНИЯ
// ============================================================

app.MapGet("/api/billing/status/{deviceId}", async (string deviceId, BillingService billing) =>
{
    if (string.IsNullOrWhiteSpace(deviceId))
        return Results.BadRequest(new { Error = "DeviceId is required" });

    return Results.Ok(await billing.GetStatusAsync(deviceId));
});

app.MapPost("/api/billing/create-invoice", async (
    CreateInvoiceRequest req,
    BillingService billing,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.DeviceId))
        return Results.BadRequest(new { Error = "DeviceId is required" });

    var (data, error) = await billing.CreateInvoiceAsync(req.DeviceId, req.PlanId, ct);
    return data is not null
        ? Results.Ok(data)
        : Results.BadRequest(new { Error = error });
});

app.MapGet("/api/billing/check-invoice/{invoiceId:long}", async (
    long invoiceId,
    BillingService billing,
    CancellationToken ct) =>
{
    var (data, error) = await billing.CheckAndFulfillInvoiceAsync(invoiceId, ct);
    return data is not null
        ? Results.Ok(data)
        : Results.NotFound(new { Error = error });
});

app.MapPost("/api/billing/restore", async (
    RestoreKeyRequest req,
    BillingService billing) =>
{
    if (string.IsNullOrWhiteSpace(req.DeviceId) || string.IsNullOrWhiteSpace(req.RecoveryKey))
        return Results.BadRequest(new { Error = "DeviceId and RecoveryKey are required" });

    var (status, error) = await billing.RestoreByKeyAsync(req.DeviceId, req.RecoveryKey);
    return status is not null
        ? Results.Ok(status)
        : Results.BadRequest(new { Error = error });
});

// Webhook от Crypto Pay (заработает автоматически при выкате на VPS с HTTPS)
app.MapPost("/api/billing/webhook", async (
    HttpRequest request,
    CryptoPayClient cryptoPay,
    BillingService billing) =>
{
    using var reader = new StreamReader(request.Body);
    var rawBody = await reader.ReadToEndAsync();
    var signature = request.Headers["crypto-pay-api-signature"].FirstOrDefault();

    if (!cryptoPay.VerifyWebhookSignature(rawBody, signature))
        return Results.Unauthorized();

    try
    {
        using var doc = JsonDocument.Parse(rawBody);
        var root = doc.RootElement;
        var updateType = root.TryGetProperty("update_type", out var ut) ? ut.GetString() : null;

        if (string.Equals(updateType, "invoice_paid", StringComparison.OrdinalIgnoreCase) &&
            root.TryGetProperty("payload", out var payloadEl) &&
            payloadEl.TryGetProperty("invoice_id", out var idEl))
        {
            await billing.MarkInvoicePaidFromWebhookAsync(idEl.GetInt64());
        }
    }
    catch
    {
        return Results.BadRequest();
    }

    return Results.Ok();
});

// Dev-переключатель Free/PRO (работает ТОЛЬКО в Development, в Production его нет)
if (app.Environment.IsDevelopment())
{
    app.MapPost("/api/billing/dev-toggle", async (
        DevToggleProRequest req,
        BillingService billing) =>
    {
        if (string.IsNullOrWhiteSpace(req.DeviceId))
            return Results.BadRequest();

        return Results.Ok(await billing.DevSetProAsync(req.DeviceId, req.IsPro));
    });
}

// Конфигурация приложения (минимальная версия, поддержка, донаты)
app.MapGet("/api/app/config", (BillingService billing) =>
    Results.Ok(billing.GetAppConfig()));

// Донат через Crypto Pay API (@CryptoBot) — отдельно от подписок PRO
app.MapPost("/api/billing/create-donation", async (
    CreateDonationInvoiceRequest req,
    BillingService billing,
    CancellationToken ct) =>
{
    var deviceId = string.IsNullOrWhiteSpace(req.DeviceId) ? "anonymous" : req.DeviceId;
    var (data, error) = await billing.CreateDonationInvoiceAsync(deviceId, req.AmountUsd, ct);
    return data is not null
        ? Results.Ok(data)
        : Results.BadRequest(new { Error = error });
});

// Генерация временного PRO-ключа для тестировщиков (защищено заголовком X-Admin-Key)
app.MapPost("/api/admin/create-key", async (
    CreateBetaKeyRequest req,
    HttpRequest http,
    IConfiguration config,
    BillingService billing) =>
{
    var expectedKey = config["App:AdminApiKey"];
    var providedKey = http.Headers["X-Admin-Key"].FirstOrDefault();

    if (string.IsNullOrWhiteSpace(expectedKey) ||
        !string.Equals(providedKey, expectedKey, StringComparison.Ordinal))
    {
        return Results.Unauthorized();
    }

    return Results.Ok(await billing.CreateBetaKeyAsync(req.Days));
});

app.Run();