using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using WakeAlert.Server.Models;
using WakeAlert.Server.Services;

namespace WakeAlert.Server.Workers;

public sealed class BinanceMarketWorker(
    ServerDatabase database,
    IAlertDispatcher dispatcher,
    ILogger<BinanceMarketWorker> logger) : BackgroundService
{
    // Храним живые цены и состояние для эндпоинта /api/status
    public ConcurrentDictionary<string, decimal> LastPrices { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentDictionary<string, decimal> LastDepthUsd { get; } = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, Queue<(DateTime Utc, decimal Price)>> _priceHistory = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Queue<(DateTime Utc, decimal DepthUsd)>> _depthHistory = new(StringComparer.OrdinalIgnoreCase);

    private volatile List<CloudAlertRule> _cachedRules = [];
    private volatile bool _streamsNeedReload;

    public void NotifyRulesChanged() => _streamsNeedReload = true;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Фоновый цикл обновления правил из SQLite каждые 5 секунд
        _ = RefreshRulesLoopAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReloadRulesAsync();

                var symbols = _cachedRules
                    .Where(IsBinanceRule)
                    .Select(r => NormalizeSymbol(r.Symbol))
                    .Where(s => !string.IsNullOrEmpty(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(s => s)
                    .ToList();

                // Даже если правил пока нет — слушаем BTCUSDT для живого статуса /api/status
                if (symbols.Count == 0)
                    symbols.Add("btcusdt");

                var streamQuery = string.Join(
                    "/",
                    symbols.SelectMany(s => new[] { $"{s}@miniTicker", $"{s}@depth20@1000ms" }));

                var uri = new Uri($"wss://stream.binance.com:9443/stream?streams={streamQuery}");
                _streamsNeedReload = false;

                await RunWebSocketSessionAsync(uri, symbols, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Binance WebSocket error. Reconnecting in 5s...");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task RefreshRulesLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                await ReloadRulesAsync();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Error refreshing rules cache");
            }
        }
    }

    private async Task ReloadRulesAsync()
    {
        var all = await database.GetAllActiveRulesAsync();
        var binanceRules = all.Where(IsBinanceRule).ToList();

        var oldSymbols = _cachedRules.Select(r => NormalizeSymbol(r.Symbol)).ToHashSet();
        var newSymbols = binanceRules.Select(r => NormalizeSymbol(r.Symbol)).ToHashSet();

        _cachedRules = binanceRules;

        if (!oldSymbols.SetEquals(newSymbols))
            _streamsNeedReload = true;
    }

    private async Task RunWebSocketSessionAsync(Uri uri, List<string> symbols, CancellationToken stoppingToken)
    {
        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

        logger.LogInformation("Connecting to Binance WebSocket for: {Symbols}", string.Join(", ", symbols));
        await ws.ConnectAsync(uri, stoppingToken);
        logger.LogInformation("Binance WebSocket connected.");

        var buffer = new byte[16 * 1024];
        using var messageStream = new MemoryStream();

        while (ws.State == WebSocketState.Open && !stoppingToken.IsCancellationRequested)
        {
            if (_streamsNeedReload)
            {
                logger.LogInformation("Symbols changed — reloading Binance WebSocket subscription...");
                break;
            }

            messageStream.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, stoppingToken);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;

                messageStream.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            var json = Encoding.UTF8.GetString(messageStream.GetBuffer(), 0, (int)messageStream.Length);
            await ProcessBinanceMessageAsync(json, stoppingToken);
        }
    }

    private async Task ProcessBinanceMessageAsync(string json, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("stream", out var streamEl) ||
            !root.TryGetProperty("data", out var dataEl))
            return;

        var stream = streamEl.GetString() ?? string.Empty;
        var atIdx = stream.IndexOf('@');
        if (atIdx <= 0) return;

        var symbol = stream[..atIdx].ToUpperInvariant();
        var utcNow = DateTime.UtcNow;

        if (stream.EndsWith("@miniTicker", StringComparison.OrdinalIgnoreCase))
        {
            if (dataEl.TryGetProperty("c", out var closeEl) &&
                decimal.TryParse(closeEl.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var price) &&
                price > 0)
            {
                await HandlePriceTickAsync(symbol, price, utcNow, ct);
            }
        }
        else if (stream.Contains("@depth20", StringComparison.OrdinalIgnoreCase))
        {
            await HandleOrderBookSnapshotAsync(symbol, dataEl, utcNow, ct);
        }
    }

    private async Task HandlePriceTickAsync(string symbol, decimal price, DateTime utcNow, CancellationToken ct)
    {
        LastPrices[symbol] = price;

        var history = _priceHistory.GetOrAdd(symbol, _ => new Queue<(DateTime, decimal)>());
        history.Enqueue((utcNow, price));
        while (history.Count > 0 && utcNow - history.Peek().Utc > TimeSpan.FromMinutes(65))
            history.Dequeue();

        var matchingRules = _cachedRules.Where(r =>
            r.IsEnabled &&
            string.Equals(r.Symbol, symbol, StringComparison.OrdinalIgnoreCase) &&
            r.AlertType is CloudAlertType.PriceAbove or CloudAlertType.PriceBelow or CloudAlertType.PumpDumpPercent);

        foreach (var rule in matchingRules)
        {
            if (!CanTrigger(rule, utcNow))
                continue;

            switch (rule.AlertType)
            {
                case CloudAlertType.PriceAbove when price >= rule.TargetValue:
                    await FireRuleAsync(rule, utcNow,
                        $"{symbol} ≥ ${rule.TargetValue:N2}",
                        $"Price broke above target: current ${price:N2}", ct);
                    break;

                case CloudAlertType.PriceBelow when price <= rule.TargetValue:
                    await FireRuleAsync(rule, utcNow,
                        $"{symbol} ≤ ${rule.TargetValue:N2}",
                        $"Price dropped below target: current ${price:N2}", ct);
                    break;

                case CloudAlertType.PumpDumpPercent:
                    var window = TimeSpan.FromMinutes(Math.Clamp(rule.WindowMinutes, 1, 60));
                    var baseline = FindBaselinePrice(history, utcNow - window);
                    if (baseline is > 0)
                    {
                        var changePct = ((price - baseline.Value) / baseline.Value) * 100m;
                        if (Math.Abs(changePct) >= rule.TargetValue)
                        {
                            var dir = changePct > 0 ? "PUMP 🚀" : "DUMP 🔻";
                            await FireRuleAsync(rule, utcNow,
                                $"{symbol} {dir} {changePct:+0.00;-0.00}%",
                                $"Moved from ${baseline.Value:N2} to ${price:N2} in {rule.WindowMinutes}m", ct);
                        }
                    }
                    break;
            }
        }
    }

    private async Task HandleOrderBookSnapshotAsync(string symbol, JsonElement data, DateTime utcNow, CancellationToken ct)
    {
        decimal maxBidWallUsd = 0, maxBidWallPrice = 0, totalBidsUsd = 0;
        decimal maxAskWallUsd = 0, maxAskWallPrice = 0, totalAsksUsd = 0;

        ParseOrderBookSide(data, "bids", out maxBidWallUsd, out maxBidWallPrice, out totalBidsUsd);
        ParseOrderBookSide(data, "asks", out maxAskWallUsd, out maxAskWallPrice, out totalAsksUsd);

        var totalDepthUsd = totalBidsUsd + totalAsksUsd;
        if (totalDepthUsd <= 0)
            return;

        LastDepthUsd[symbol] = totalDepthUsd;

        var history = _depthHistory.GetOrAdd(symbol, _ => new Queue<(DateTime, decimal)>());
        history.Enqueue((utcNow, totalDepthUsd));
        while (history.Count > 0 && utcNow - history.Peek().Utc > TimeSpan.FromMinutes(65))
            history.Dequeue();

        var matchingRules = _cachedRules.Where(r =>
            r.IsEnabled &&
            string.Equals(r.Symbol, symbol, StringComparison.OrdinalIgnoreCase) &&
            r.AlertType is CloudAlertType.OrderBookWallUsd or CloudAlertType.OrderBookVolumeSpike);

        foreach (var rule in matchingRules)
        {
            if (!CanTrigger(rule, utcNow))
                continue;

            if (rule.AlertType == CloudAlertType.OrderBookWallUsd)
            {
                var biggestWall = Math.Max(maxBidWallUsd, maxAskWallUsd);
                if (biggestWall >= rule.TargetValue)
                {
                    var isBid = maxBidWallUsd >= maxAskWallUsd;
                    var side = isBid ? "BUY WALL (BID)" : "SELL WALL (ASK)";
                    var wallPrice = isBid ? maxBidWallPrice : maxAskWallPrice;

                    await FireRuleAsync(rule, utcNow,
                        $"{symbol} {side}",
                        $"Large order ${biggestWall:N0} detected at ${wallPrice:N2}", ct);
                }
            }
            else if (rule.AlertType == CloudAlertType.OrderBookVolumeSpike)
            {
                var window = TimeSpan.FromMinutes(Math.Clamp(rule.WindowMinutes, 1, 60));
                var baselineDepth = FindBaselinePrice(history, utcNow - window);
                if (baselineDepth is > 0)
                {
                    var spikePct = ((totalDepthUsd - baselineDepth.Value) / baselineDepth.Value) * 100m;
                    if (spikePct >= rule.TargetValue)
                    {
                        var bias = totalBidsUsd >= totalAsksUsd ? "Bids dominant" : "Asks dominant";
                        await FireRuleAsync(rule, utcNow,
                            $"{symbol} OrderBook +{spikePct:0.0}%",
                            $"Top-20 liquidity surged to ${totalDepthUsd:N0} ({bias})", ct);
                    }
                }
            }
        }
    }

    private static void ParseOrderBookSide(
        JsonElement data,
        string sideProperty,
        out decimal maxWallUsd,
        out decimal maxWallPrice,
        out decimal totalUsd)
    {
        maxWallUsd = 0;
        maxWallPrice = 0;
        totalUsd = 0;

        if (!data.TryGetProperty(sideProperty, out var levels) || levels.ValueKind != JsonValueKind.Array)
            return;

        foreach (var level in levels.EnumerateArray())
        {
            if (level.GetArrayLength() < 2)
                continue;

            if (decimal.TryParse(level[0].GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var p) &&
                decimal.TryParse(level[1].GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var q))
            {
                var usd = p * q;
                totalUsd += usd;
                if (usd > maxWallUsd)
                {
                    maxWallUsd = usd;
                    maxWallPrice = p;
                }
            }
        }
    }

    private static decimal? FindBaselinePrice(Queue<(DateTime Utc, decimal Val)> history, DateTime cutoffUtc)
    {
        foreach (var entry in history)
        {
            if (entry.Utc >= cutoffUtc)
                return entry.Val;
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

    private static bool IsBinanceRule(CloudAlertRule r) =>
        r.AlertType is CloudAlertType.PriceAbove
            or CloudAlertType.PriceBelow
            or CloudAlertType.PumpDumpPercent
            or CloudAlertType.OrderBookWallUsd
            or CloudAlertType.OrderBookVolumeSpike;

    private static string NormalizeSymbol(string? symbol) =>
        (symbol ?? string.Empty).Trim().Replace("/", "").ToLowerInvariant();
}