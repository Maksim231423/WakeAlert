using System.Text.Json;

namespace WakeAlertApp.Models;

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
    PriceAbove = 0,
    PriceBelow = 1,
    PumpDumpPercent = 2,
    OrderBookWallUsd = 3,
    OrderBookVolumeSpike = 4,
    WhaleWalletMove = 5,
    Liquidation = 6
}

public sealed class CloudRuleConfig
{
    public int? ServerRuleId { get; set; }
    public CryptoExchange Exchange { get; set; } = CryptoExchange.Binance;
    public MarketType Market { get; set; } = MarketType.Spot;
    public AlertSideFilter SideFilter { get; set; } = AlertSideFilter.Any;
    public CloudAlertType AlertType { get; set; } = CloudAlertType.PriceAbove;
    public string Symbol { get; set; } = "BTCUSDT";
    public decimal TargetValue { get; set; }
    public decimal TargetPrice { get; set; }
    public int WindowMinutes { get; set; } = 5;
    public string WalletAddress { get; set; } = string.Empty;

    public string ToJson() => JsonSerializer.Serialize(this);

    public static CloudRuleConfig? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<CloudRuleConfig>(json);
        }
        catch
        {
            return null;
        }
    }
}