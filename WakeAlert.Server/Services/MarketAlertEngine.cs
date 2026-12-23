using System.Collections.Concurrent;
using WakeAlert.Server.Models;

namespace WakeAlert.Server.Services;

public readonly record struct OrderBookMetrics(
    decimal MaxBidWallUsd,
    decimal MaxBidWallPrice,
    decimal TotalBidsUsd,
    decimal MaxAskWallUsd,
    decimal MaxAskWallPrice,
    decimal TotalAsksUsd)
{
    public decimal TotalDepthUsd => TotalBidsUsd + TotalAsksUsd;
}

public sealed class MarketAlertEngine(
    ServerDatabase database,
    IAlertDispatcher dispatcher,
    ILogger<MarketAlertEngine> logger)
{
    public ConcurrentDictionary<string, decimal> LastPrices { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentDictionary<string, decimal> LastDepthUsd { get; } = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, Queue<(DateTime Utc, decimal Value)>> _priceHistory = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Queue<(DateTime Utc, decimal Value)>> _depthHistory = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _reloadLock = new(1, 1);

    private volatile List<CloudAlertRule> _marketRules = [];
    private DateTime _lastReloadUtc = DateTime.MinValue;

    public event Action? RulesChanged;

    public async Task RefreshRulesAsync(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _lastReloadUtc) < TimeSpan.FromSeconds(4))
            return;

        await _reloadLock.WaitAsync();
        try
        {
            if (!force && (DateTime.UtcNow - _lastReloadUtc) < TimeSpan.FromSeconds(4))
                return;

            var all = await database.GetAllActiveRulesAsync();
            _marketRules = all.Where(IsMarketRule).ToList();
            _lastReloadUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to refresh active market rules");
        }
        finally
        {
            _reloadLock.Release();
        }
    }

    public async Task NotifyRulesChangedAsync()
    {
        await RefreshRulesAsync(force: true);
        RulesChanged?.Invoke();
    }

    public List<string> GetSubscribedSymbols(CryptoExchange exchange, MarketType market)
    {
        return _marketRules
            .Where(r =>
                r.IsEnabled &&
                r.Exchange == exchange &&
                r.Market == market &&
                r.AlertType != CloudAlertType.Liquidation &&
                !(r.AlertType == CloudAlertType.OrderBookWallUsd && r.TargetPrice > 0))
            .Select(r => NormalizeSymbol(r.Symbol))
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<string> GetLiquidationSymbols(CryptoExchange exchange)
    {
        return _marketRules
            .Where(r =>
                r.IsEnabled &&
                r.Exchange == exchange &&
                r.AlertType == CloudAlertType.Liquidation)
            .Select(r => NormalizeSymbol(r.Symbol))
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<CloudAlertRule> GetDeepOrderBookRules()
    {
        return _marketRules
            .Where(r =>
                r.IsEnabled &&
                r.AlertType == CloudAlertType.OrderBookWallUsd &&
                r.TargetPrice > 0)
            .ToList();
    }

    public async Task ProcessPriceTickAsync(
        CryptoExchange exchange,
        MarketType market,
        string symbol,
        decimal price,
        DateTime utcNow,
        CancellationToken ct)
    {
        if (price <= 0)
            return;

        symbol = NormalizeSymbol(symbol);
        var key = BuildKey(exchange, market, symbol);
        LastPrices[key] = price;

        var history = _priceHistory.GetOrAdd(key, _ => new Queue<(DateTime, decimal)>());
        lock (history)
        {
            history.Enqueue((utcNow, price));
            while (history.Count > 0 && utcNow - history.Peek().Utc > TimeSpan.FromMinutes(65))
                history.Dequeue();
        }

        var matchingRules = _marketRules.Where(r =>
            r.IsEnabled &&
            r.Exchange == exchange &&
            r.Market == market &&
            string.Equals(r.Symbol, symbol, StringComparison.OrdinalIgnoreCase) &&
            r.AlertType is CloudAlertType.PriceAbove or CloudAlertType.PriceBelow or CloudAlertType.PumpDumpPercent);

        var tag = FormatMarketTag(exchange, market);

        foreach (var rule in matchingRules)
        {
            if (!CanTrigger(rule, utcNow))
                continue;

            switch (rule.AlertType)
            {
                case CloudAlertType.PriceAbove when price >= rule.TargetValue:
                    await FireRuleAsync(rule, utcNow,
                        $"{symbol} ≥ ${FormatPrice(rule.TargetValue)}",
                        $"{tag} • Price broke above target: now ${FormatPrice(price)}", ct);
                    break;

                case CloudAlertType.PriceBelow when price <= rule.TargetValue:
                    await FireRuleAsync(rule, utcNow,
                        $"{symbol} ≤ ${FormatPrice(rule.TargetValue)}",
                        $"{tag} • Price dropped below target: now ${FormatPrice(price)}", ct);
                    break;

                case CloudAlertType.PumpDumpPercent:
                    var window = TimeSpan.FromMinutes(Math.Clamp(rule.WindowMinutes, 1, 60));
                    var baseline = FindBaseline(history, utcNow - window);
                    if (baseline is > 0)
                    {
                        var changePct = ((price - baseline.Value) / baseline.Value) * 100m;
                        if (Math.Abs(changePct) >= rule.TargetValue)
                        {
                            var dir = changePct > 0 ? "PUMP" : "DUMP";
                            await FireRuleAsync(rule, utcNow,
                                $"{symbol} {dir} {changePct:+0.00;-0.00}%",
                                $"{tag} • Moved ${FormatPrice(baseline.Value)} → ${FormatPrice(price)} in {rule.WindowMinutes}m", ct);
                        }
                    }
                    break;
            }
        }
    }

    public async Task ProcessOrderBookAsync(
        CryptoExchange exchange,
        MarketType market,
        string symbol,
        OrderBookMetrics book,
        DateTime utcNow,
        CancellationToken ct)
    {
        var totalDepthUsd = book.TotalDepthUsd;
        if (totalDepthUsd <= 0)
            return;

        symbol = NormalizeSymbol(symbol);
        var key = BuildKey(exchange, market, symbol);
        LastDepthUsd[key] = totalDepthUsd;

        var history = _depthHistory.GetOrAdd(key, _ => new Queue<(DateTime, decimal)>());
        lock (history)
        {
            history.Enqueue((utcNow, totalDepthUsd));
            while (history.Count > 0 && utcNow - history.Peek().Utc > TimeSpan.FromMinutes(65))
                history.Dequeue();
        }

        var matchingRules = _marketRules.Where(r =>
            r.IsEnabled &&
            r.Exchange == exchange &&
            r.Market == market &&
            string.Equals(r.Symbol, symbol, StringComparison.OrdinalIgnoreCase) &&
            (r.AlertType == CloudAlertType.OrderBookVolumeSpike ||
             (r.AlertType == CloudAlertType.OrderBookWallUsd && r.TargetPrice <= 0)));

        var tag = FormatMarketTag(exchange, market);

        foreach (var rule in matchingRules)
        {
            if (!CanTrigger(rule, utcNow))
                continue;

            if (rule.AlertType == CloudAlertType.OrderBookWallUsd)
            {
                decimal biggestWall;
                decimal wallPrice;
                bool isBid;

                switch (rule.SideFilter)
                {
                    case AlertSideFilter.LongOrBuy:
                        biggestWall = book.MaxBidWallUsd;
                        wallPrice = book.MaxBidWallPrice;
                        isBid = true;
                        break;

                    case AlertSideFilter.ShortOrSell:
                        biggestWall = book.MaxAskWallUsd;
                        wallPrice = book.MaxAskWallPrice;
                        isBid = false;
                        break;

                    default:
                        isBid = book.MaxBidWallUsd >= book.MaxAskWallUsd;
                        biggestWall = isBid ? book.MaxBidWallUsd : book.MaxAskWallUsd;
                        wallPrice = isBid ? book.MaxBidWallPrice : book.MaxAskWallPrice;
                        break;
                }

                if (biggestWall >= rule.TargetValue)
                {
                    var side = isBid ? "BUY WALL (BID)" : "SELL WALL (ASK)";
                    await FireRuleAsync(rule, utcNow,
                        $"{symbol} {side}",
                        $"{tag} • Order ${biggestWall:N0} detected at ${FormatPrice(wallPrice)}", ct);
                }
            }
            else if (rule.AlertType == CloudAlertType.OrderBookVolumeSpike)
            {
                var window = TimeSpan.FromMinutes(Math.Clamp(rule.WindowMinutes, 1, 60));
                var baselineDepth = FindBaseline(history, utcNow - window);
                if (baselineDepth is > 0)
                {
                    var spikePct = ((totalDepthUsd - baselineDepth.Value) / baselineDepth.Value) * 100m;
                    if (spikePct >= rule.TargetValue)
                    {
                        var bias = book.TotalBidsUsd >= book.TotalAsksUsd ? "Bids dominant" : "Asks dominant";
                        await FireRuleAsync(rule, utcNow,
                            $"{symbol} OrderBook +{spikePct:0.0}%",
                            $"{tag} • Top-20 liquidity surged to ${totalDepthUsd:N0} ({bias})", ct);
                    }
                }
            }
        }
    }

    public async Task ProcessLiquidationAsync(
        CryptoExchange exchange,
        string symbol,
        bool isLongLiquidated,
        decimal price,
        decimal quantity,
        DateTime utcNow,
        CancellationToken ct)
    {
        if (price <= 0 || quantity <= 0)
            return;

        symbol = NormalizeSymbol(symbol);

        var matchingRules = _marketRules.Where(r =>
            r.IsEnabled &&
            r.Exchange == exchange &&
            r.AlertType == CloudAlertType.Liquidation &&
            string.Equals(r.Symbol, symbol, StringComparison.OrdinalIgnoreCase)).ToList();

        if (matchingRules.Count == 0)
            return;

        var usdValue = price * quantity;
        var sideWord = isLongLiquidated ? "LONG" : "SHORT";
        var tag = FormatMarketTag(exchange, MarketType.Futures);

        logger.LogInformation(
            "LIQ tick | {Exchange} {Symbol} | {Side} | ${Usd:N0} @ ${Price}",
            exchange, symbol, sideWord, usdValue, FormatPrice(price));

        foreach (var rule in matchingRules)
        {
            if (usdValue < rule.TargetValue)
                continue;

            if (rule.SideFilter == AlertSideFilter.LongOrBuy && !isLongLiquidated)
                continue;

            if (rule.SideFilter == AlertSideFilter.ShortOrSell && isLongLiquidated)
                continue;

            if (!CanTrigger(rule, utcNow))
                continue;

            await FireRuleAsync(rule, utcNow,
                $"{symbol} {sideWord} LIQUIDATED",
                $"{tag} • ${usdValue:N0} {sideWord.ToLowerInvariant()} rekt at ${FormatPrice(price)}", ct);
        }
    }

    public async Task TryFireDeepWallAsync(
        CloudAlertRule rule,
        decimal wallUsd,
        decimal wallPrice,
        bool isBid,
        DateTime utcNow,
        CancellationToken ct)
    {
        if (!rule.IsEnabled || wallUsd < rule.TargetValue || !CanTrigger(rule, utcNow))
            return;

        var side = isBid ? "BUY ORDER (BID)" : "SELL ORDER (ASK)";
        var tag = FormatMarketTag(rule.Exchange, rule.Market);

        await FireRuleAsync(rule, utcNow,
            $"{rule.Symbol} {side} @ ${FormatPrice(wallPrice)}",
            $"{tag} • Whale order ${wallUsd:N0} placed near target ${FormatPrice(rule.TargetPrice)}", ct);
    }

    private static decimal? FindBaseline(Queue<(DateTime Utc, decimal Value)> history, DateTime cutoffUtc)
    {
        lock (history)
        {
            foreach (var entry in history)
            {
                if (entry.Utc >= cutoffUtc)
                    return entry.Value;
            }
        }
        return null;
    }

    private static bool CanTrigger(CloudAlertRule rule, DateTime utcNow)
    {
        if (rule.CooldownSeconds <= 0 || !rule.LastTriggeredAtUtc.HasValue)
            return true;

        return (utcNow - rule.LastTriggeredAtUtc.Value).TotalSeconds >= rule.CooldownSeconds;
    }

    private async Task FireRuleAsync(CloudAlertRule rule, DateTime utcNow, string title, string message, CancellationToken ct)
    {
        rule.LastTriggeredAtUtc = utcNow;
        await database.MarkRuleTriggeredAsync(rule.Id, utcNow);
        await dispatcher.DispatchAsync(rule, title, message, ct);
    }

    private static string BuildKey(CryptoExchange exchange, MarketType market, string symbol) =>
        $"{exchange}:{market}:{symbol}";

    private static string FormatMarketTag(CryptoExchange exchange, MarketType market) =>
        $"{exchange} {(market == MarketType.Futures ? "Futures" : "Spot")}";

    private static string FormatPrice(decimal price) =>
        price >= 1m ? price.ToString("N2") : price.ToString("0.########");

    public static string NormalizeSymbol(string? symbol) =>
        (symbol ?? string.Empty).Trim().Replace("/", "").Replace("-", "").ToUpperInvariant();

    private static bool IsMarketRule(CloudAlertRule r) =>
        r.AlertType is CloudAlertType.PriceAbove
            or CloudAlertType.PriceBelow
            or CloudAlertType.PumpDumpPercent
            or CloudAlertType.OrderBookWallUsd
            or CloudAlertType.OrderBookVolumeSpike
            or CloudAlertType.Liquidation;
}