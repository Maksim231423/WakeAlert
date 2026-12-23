using SQLite;

namespace WakeAlert.Server.Models;

public enum CryptoExchange
{
    Binance = 0,
    Bybit = 1,
    OKX = 2,
    WhiteBIT = 3
}

public enum MarketType
{
    Spot = 0,
    Futures = 1
}

public enum AlertSideFilter
{
    Any = 0,
    LongOrBuy = 1,
    ShortOrSell = 2
}

public enum CloudAlertType
{
    PriceAbove = 0,           // Цена >= TargetValue (USDT)
    PriceBelow = 1,           // Цена <= TargetValue (USDT)
    PumpDumpPercent = 2,      // Изменение цены на ±TargetValue (%) за WindowMinutes
    OrderBookWallUsd = 3,     // Крупная заявка (стенка) в стакане >= TargetValue (USD)
    OrderBookVolumeSpike = 4, // Всплеск суммарного объёма топ-20 стакана на +TargetValue (%) за WindowMinutes
    WhaleWalletMove = 5,      // Движение с/на кошелёк кита >= TargetValue [PRO]
    Liquidation = 6           // Крупная ликвидация на фьючерсах >= TargetValue (USD) [PRO]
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
    public CryptoExchange Exchange { get; set; } = CryptoExchange.Binance;
    public MarketType Market { get; set; } = MarketType.Spot;
    public AlertSideFilter SideFilter { get; set; } = AlertSideFilter.Any;

    public string Symbol { get; set; } = "BTCUSDT";
    public decimal TargetValue { get; set; }
    public decimal TargetPrice { get; set; } // > 0 = искать стенку возле конкретной цены
    public int WindowMinutes { get; set; } = 5;
    public string WalletAddress { get; set; } = string.Empty;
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
    int CooldownSeconds = 60,
    CryptoExchange Exchange = CryptoExchange.Binance,
    MarketType Market = MarketType.Spot,
    AlertSideFilter SideFilter = AlertSideFilter.Any,
    decimal TargetPrice = 0);