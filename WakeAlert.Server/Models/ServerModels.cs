using SQLite;

namespace WakeAlert.Server.Models;

public enum CloudAlertType
{
    PriceAbove = 0,          // Цена >= TargetValue (USDT)
    PriceBelow = 1,          // Цена <= TargetValue (USDT)
    PumpDumpPercent = 2,     // Изменение цены на ±TargetValue (%) за WindowMinutes
    OrderBookWallUsd = 3,    // Крупная заявка (стенка) в топ-20 стакана >= TargetValue (USD)
    OrderBookVolumeSpike = 4,// Всплеск суммарного объёма топ-20 стакана на +TargetValue (%) за WindowMinutes
    WhaleWalletMove = 5      // Движение с/на BTC-кошелёк >= TargetValue (BTC) [PRO]
}

[Table("Devices")]
public sealed class DeviceRegistration
{
    [PrimaryKey]
    public string DeviceId { get; set; } = string.Empty;

    public string FcmToken { get; set; } = string.Empty;
    public string Platform { get; set; } = "android";
    public bool IsPro { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

[Table("CloudAlertRules")]
public sealed class CloudAlertRule
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public string DeviceId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public CloudAlertType AlertType { get; set; }

    // Для Binance: например "BTCUSDT", "ETHUSDT", "SOLUSDT"
    public string Symbol { get; set; } = "BTCUSDT";

    // Порог: цена ($), процент (%), размер стенки ($) или объём движения (BTC)
    public decimal TargetValue { get; set; }

    // Окно в минутах для PumpDumpPercent и OrderBookVolumeSpike
    public int WindowMinutes { get; set; } = 5;

    // Для WhaleWalletMove: публичный BTC-адрес (1..., 3..., bc1...)
    public string WalletAddress { get; set; } = string.Empty;

    // Последняя известная транзакция кошелька (чтобы не слать старые переводы)
    public string? LastSeenTxId { get; set; }

    public int CooldownSeconds { get; set; } = 60;
    public DateTime? LastTriggeredAtUtc { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

[Table("FiredEvents")]
public sealed class FiredAlertEvent
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public string DeviceId { get; set; } = string.Empty;

    public int RuleId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTime TriggeredAtUtc { get; set; } = DateTime.UtcNow;
}

// DTO для REST API
public sealed record RegisterDeviceRequest(
    string DeviceId,
    string FcmToken,
    bool IsPro = true,
    string Platform = "android");

public sealed record CreateCloudRuleRequest(
    string DeviceId,
    string? Name,
    CloudAlertType AlertType,
    string? Symbol,
    decimal TargetValue,
    int WindowMinutes = 5,
    string? WalletAddress = null,
    int CooldownSeconds = 60);