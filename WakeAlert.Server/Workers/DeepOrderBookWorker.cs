using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using WakeAlert.Server.Models;
using WakeAlert.Server.Services;

namespace WakeAlert.Server.Workers;

public sealed class DeepOrderBookWorker(
    MarketAlertEngine engine,
    IHttpClientFactory httpClientFactory,
    ILogger<DeepOrderBookWorker> logger) : BackgroundService
{
    private const decimal PriceToleranceRatio = 0.0025m; // ±0.25% от указанной цены
    private readonly ConcurrentDictionary<int, DateTime> _lastDiagLogUtc = new();

    private readonly record struct BookLevel(decimal Price, decimal Usd);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await engine.RefreshRulesAsync();
                var deepRules = engine.GetDeepOrderBookRules();

                if (deepRules.Count > 0)
                {
                    var groups = deepRules.GroupBy(r => (r.Exchange, r.Market, Symbol: r.Symbol.ToUpperInvariant()));
                    foreach (var group in groups)
                    {
                        if (stoppingToken.IsCancellationRequested)
                            break;

                        await CheckSymbolGroupAsync(group.Key.Exchange, group.Key.Market, group.Key.Symbol, group.ToList(), stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "DeepOrderBookWorker cycle failed");
            }

            await Task.Delay(TimeSpan.FromSeconds(4), stoppingToken);
        }
    }

    private async Task CheckSymbolGroupAsync(
        CryptoExchange exchange,
        MarketType market,
        string symbol,
        List<CloudAlertRule> rules,
        CancellationToken ct)
    {
        var (bids, asks) = await FetchDeepOrderBookAsync(exchange, market, symbol, ct);
        if (bids.Count == 0 && asks.Count == 0)
            return;

        var utcNow = DateTime.UtcNow;
        var minBid = bids.Count > 0 ? bids.Min(x => x.Price) : 0;
        var maxBid = bids.Count > 0 ? bids.Max(x => x.Price) : 0;
        var minAsk = asks.Count > 0 ? asks.Min(x => x.Price) : 0;
        var maxAsk = asks.Count > 0 ? asks.Max(x => x.Price) : 0;

        foreach (var rule in rules)
        {
            decimal bestUsd = 0;
            decimal bestPrice = 0;
            bool bestIsBid = true;

            if (rule.SideFilter is AlertSideFilter.Any or AlertSideFilter.LongOrBuy)
            {
                var bidMatch = FindBestLevelNearTarget(bids, rule.TargetPrice);
                if (bidMatch.Usd > bestUsd)
                {
                    bestUsd = bidMatch.Usd;
                    bestPrice = bidMatch.Price;
                    bestIsBid = true;
                }
            }

            if (rule.SideFilter is AlertSideFilter.Any or AlertSideFilter.ShortOrSell)
            {
                var askMatch = FindBestLevelNearTarget(asks, rule.TargetPrice);
                if (askMatch.Usd > bestUsd)
                {
                    bestUsd = askMatch.Usd;
                    bestPrice = askMatch.Price;
                    bestIsBid = false;
                }
            }

            if (bestUsd >= rule.TargetValue)
            {
                await engine.TryFireDeepWallAsync(rule, bestUsd, bestPrice, bestIsBid, utcNow, ct);
            }
            else if (!_lastDiagLogUtc.TryGetValue(rule.Id, out var prevLog) ||
                     (utcNow - prevLog) >= TimeSpan.FromSeconds(12))
            {
                _lastDiagLogUtc[rule.Id] = utcNow;
                logger.LogInformation(
                    "DeepBook Rule #{RuleId} ({Exchange}/{Market} {Symbol} @ ${Target:N2}): Bids=[${MinBid:N2}..${MaxBid:N2}], Asks=[${MinAsk:N2}..${MaxAsk:N2}], BestNear=${BestUsd:N0} (need >= ${Need:N0})",
                    rule.Id, exchange, market, symbol, rule.TargetPrice,
                    minBid, maxBid, minAsk, maxAsk, bestUsd, rule.TargetValue);
            }
        }
    }

    private static BookLevel FindBestLevelNearTarget(List<BookLevel> levels, decimal targetPrice)
    {
        BookLevel best = default;
        if (targetPrice <= 0)
            return best;

        foreach (var lvl in levels)
        {
            var diffRatio = Math.Abs(lvl.Price - targetPrice) / targetPrice;
            if (diffRatio <= PriceToleranceRatio && lvl.Usd > best.Usd)
                best = lvl;
        }

        return best;
    }

    private async Task<(List<BookLevel> Bids, List<BookLevel> Asks)> FetchDeepOrderBookAsync(
        CryptoExchange exchange,
        MarketType market,
        string symbol,
        CancellationToken ct)
    {
        try
        {
            var client = httpClientFactory.CreateClient("ExchangeRest");

            if (exchange == CryptoExchange.Binance)
            {
                var url = market == MarketType.Futures
                    ? $"https://fapi.binance.com/fapi/v1/depth?symbol={symbol}&limit=1000"
                    : $"https://api.binance.com/api/v3/depth?symbol={symbol}&limit=5000";

                using var resp = await client.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode)
                    return ([], []);

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                return (ParseLevels(doc.RootElement, "bids"), ParseLevels(doc.RootElement, "asks"));
            }

            if (exchange == CryptoExchange.Bybit)
            {
                var category = market == MarketType.Futures ? "linear" : "spot";
                var limit = market == MarketType.Futures ? 500 : 200;
                var url = $"https://api.bybit.com/v5/market/orderbook?category={category}&symbol={symbol}&limit={limit}";

                using var resp = await client.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode)
                    return ([], []);

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                if (root.TryGetProperty("retCode", out var rc) && rc.GetInt32() != 0)
                    return ([], []);

                if (!root.TryGetProperty("result", out var resEl))
                    return ([], []);

                return (ParseLevels(resEl, "b"), ParseLevels(resEl, "a"));
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Deep orderbook fetch error ({Exchange}/{Market}/{Symbol}): {Msg}",
                exchange, market, symbol, ex.Message);
        }

        return ([], []);
    }

    private static List<BookLevel> ParseLevels(JsonElement container, string propName)
    {
        var result = new List<BookLevel>();
        if (!container.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in arr.EnumerateArray())
        {
            if (item.GetArrayLength() < 2)
                continue;

            if (decimal.TryParse(item[0].GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var p) &&
                decimal.TryParse(item[1].GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var q) &&
                p > 0 && q > 0)
            {
                result.Add(new BookLevel(p, p * q));
            }
        }

        return result;
    }
}