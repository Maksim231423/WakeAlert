using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using WakeAlert.Server.Models;
using WakeAlert.Server.Services;

namespace WakeAlert.Server.Workers;

public sealed class BinanceMarketWorker(
    MarketAlertEngine engine,
    ILogger<BinanceMarketWorker> logger) : BackgroundService
{
    private enum BinanceFeedKind
    {
        SpotAll,
        FuturesMarket, // wss://fstream.binance.com/market/stream (@miniTicker, @forceOrder)
        FuturesPublic  // wss://fstream.binance.com/public/stream (@depth20@500ms)
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await engine.RefreshRulesAsync(force: true);

        await Task.WhenAll(
            RunFeedLoopAsync(BinanceFeedKind.SpotAll, stoppingToken),
            RunFeedLoopAsync(BinanceFeedKind.FuturesMarket, stoppingToken),
            RunFeedLoopAsync(BinanceFeedKind.FuturesPublic, stoppingToken));
    }

    private async Task RunFeedLoopAsync(BinanceFeedKind feed, CancellationToken stoppingToken)
    {
        var (endpoint, market, label) = feed switch
        {
            BinanceFeedKind.SpotAll => (new Uri("wss://stream.binance.com:9443/stream"), MarketType.Spot, "Spot"),
            BinanceFeedKind.FuturesMarket => (new Uri("wss://fstream.binance.com/market/stream"), MarketType.Futures, "Futures/Market"),
            BinanceFeedKind.FuturesPublic => (new Uri("wss://fstream.binance.com/public/stream"), MarketType.Futures, "Futures/Public"),
            _ => throw new ArgumentOutOfRangeException(nameof(feed))
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            using var reloadCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            List<string> activeStreams = [];

            void OnRulesChanged()
            {
                var updated = BuildDesiredStreams(feed);
                if (!updated.SequenceEqual(activeStreams, StringComparer.OrdinalIgnoreCase))
                {
                    try { reloadCts.Cancel(); } catch { }
                }
            }

            engine.RulesChanged += OnRulesChanged;
            try
            {
                await engine.RefreshRulesAsync();
                activeStreams = BuildDesiredStreams(feed);

                if (activeStreams.Count == 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), reloadCts.Token);
                    continue;
                }

                await RunWebSocketSessionAsync(endpoint, market, label, activeStreams, reloadCts.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // Переподписка при изменении правил
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is WebSocketException or IOException)
            {
                logger.LogWarning("Binance {Label} WS disconnected ({Message}). Reconnecting in 5s...", label, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Binance {Label} WebSocket error. Reconnecting in 5s...", label);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            finally
            {
                engine.RulesChanged -= OnRulesChanged;
            }
        }
    }

    private List<string> BuildDesiredStreams(BinanceFeedKind feed)
    {
        var streams = new List<string>();

        switch (feed)
        {
            case BinanceFeedKind.SpotAll:
                {
                    var symbols = engine.GetSubscribedSymbols(CryptoExchange.Binance, MarketType.Spot);
                    if (symbols.Count == 0)
                        symbols.Add("BTCUSDT");

                    foreach (var s in symbols)
                    {
                        var lower = s.ToLowerInvariant();
                        streams.Add($"{lower}@miniTicker");
                        streams.Add($"{lower}@depth20@1000ms");
                    }
                    break;
                }

            case BinanceFeedKind.FuturesMarket:
                {
                    foreach (var s in engine.GetSubscribedSymbols(CryptoExchange.Binance, MarketType.Futures))
                        streams.Add($"{s.ToLowerInvariant()}@miniTicker");

                    foreach (var ls in engine.GetLiquidationSymbols(CryptoExchange.Binance))
                        streams.Add($"{ls.ToLowerInvariant()}@forceOrder");
                    break;
                }

            case BinanceFeedKind.FuturesPublic:
                {
                    foreach (var s in engine.GetSubscribedSymbols(CryptoExchange.Binance, MarketType.Futures))
                        streams.Add($"{s.ToLowerInvariant()}@depth20@500ms");
                    break;
                }
        }

        return streams
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task RunWebSocketSessionAsync(
        Uri uri,
        MarketType market,
        string label,
        List<string> streams,
        CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

        logger.LogInformation("Connecting to Binance {Label} WS ({Count} streams): {Streams}",
            label, streams.Count, string.Join(", ", streams));
        await ws.ConnectAsync(uri, ct);
        logger.LogInformation("Binance {Label} WS connected. Sending SUBSCRIBE...", label);

        var subPayload = JsonSerializer.Serialize(new
        {
            method = "SUBSCRIBE",
            @params = streams,
            id = 1
        });
        await ws.SendAsync(Encoding.UTF8.GetBytes(subPayload), WebSocketMessageType.Text, endOfMessage: true, ct);

        var buffer = new byte[32 * 1024];
        using var messageStream = new MemoryStream();

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            messageStream.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    logger.LogWarning("Binance {Label} WS closed by server: {Status} {Desc}",
                        label, result.CloseStatus, result.CloseStatusDescription);
                    return;
                }

                messageStream.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            var json = Encoding.UTF8.GetString(messageStream.GetBuffer(), 0, (int)messageStream.Length);
            await ProcessBinanceMessageAsync(market, label, json, ct);
        }
    }

    private async Task ProcessBinanceMessageAsync(
        MarketType market,
        string label,
        string json,
        CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("id", out _) || root.TryGetProperty("error", out _))
        {
            logger.LogInformation("Binance {Label} WS control response: {Raw}", label, json);
            return;
        }

        string stream;
        JsonElement dataEl;

        if (root.TryGetProperty("stream", out var streamEl) && root.TryGetProperty("data", out dataEl))
        {
            stream = streamEl.GetString() ?? string.Empty;
        }
        else if (root.TryGetProperty("e", out var evEl) &&
                 string.Equals(evEl.GetString(), "forceOrder", StringComparison.OrdinalIgnoreCase))
        {
            stream = "!forceOrder@arr";
            dataEl = root;
        }
        else
        {
            return;
        }

        var utcNow = DateTime.UtcNow;

        if (stream.Equals("!forceOrder@arr", StringComparison.OrdinalIgnoreCase) ||
            stream.EndsWith("@forceOrder", StringComparison.OrdinalIgnoreCase))
        {
            if (dataEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in dataEl.EnumerateArray())
                    await HandleForceOrderElementAsync(item, utcNow, ct);
            }
            else if (dataEl.ValueKind == JsonValueKind.Object)
            {
                await HandleForceOrderElementAsync(dataEl, utcNow, ct);
            }
            return;
        }

        var atIdx = stream.IndexOf('@');
        if (atIdx <= 0)
            return;

        var streamSymbol = stream[..atIdx].ToUpperInvariant();

        if (stream.EndsWith("@miniTicker", StringComparison.OrdinalIgnoreCase))
        {
            if (dataEl.TryGetProperty("c", out var closeEl) && TryReadDecimal(closeEl, out var price))
            {
                await engine.ProcessPriceTickAsync(CryptoExchange.Binance, market, streamSymbol, price, utcNow, ct);
            }
        }
        else if (stream.Contains("@depth20", StringComparison.OrdinalIgnoreCase))
        {
            ParseSide(dataEl, "bids", "b", out var maxBidUsd, out var maxBidPrice, out var totalBidsUsd);
            ParseSide(dataEl, "asks", "a", out var maxAskUsd, out var maxAskPrice, out var totalAsksUsd);

            var metrics = new OrderBookMetrics(
                maxBidUsd, maxBidPrice, totalBidsUsd,
                maxAskUsd, maxAskPrice, totalAsksUsd);

            await engine.ProcessOrderBookAsync(CryptoExchange.Binance, market, streamSymbol, metrics, utcNow, ct);
        }
    }

    private async Task HandleForceOrderElementAsync(JsonElement container, DateTime utcNow, CancellationToken ct)
    {
        var orderEl = container.TryGetProperty("o", out var nested) && nested.ValueKind == JsonValueKind.Object
            ? nested
            : container;

        var symbol = orderEl.TryGetProperty("s", out var symEl) ? symEl.GetString()?.ToUpperInvariant() : null;
        var sideStr = orderEl.TryGetProperty("S", out var sEl) ? sEl.GetString() : null;

        decimal price = 0;
        if (orderEl.TryGetProperty("ap", out var apEl))
            TryReadDecimal(apEl, out price);
        if (price <= 0 && orderEl.TryGetProperty("p", out var pEl))
            TryReadDecimal(pEl, out price);

        decimal qty = 0;
        if (orderEl.TryGetProperty("q", out var qEl))
            TryReadDecimal(qEl, out qty);
        if (qty <= 0 && orderEl.TryGetProperty("z", out var zEl))
            TryReadDecimal(zEl, out qty);

        if (!string.IsNullOrEmpty(symbol) && !string.IsNullOrEmpty(sideStr) && price > 0 && qty > 0)
        {
            // Binance forceOrder: SELL = ликвидация ЛОНГА, BUY = ликвидация ШОРТА
            bool isLongLiquidated = string.Equals(sideStr, "SELL", StringComparison.OrdinalIgnoreCase);
            await engine.ProcessLiquidationAsync(CryptoExchange.Binance, symbol, isLongLiquidated, price, qty, utcNow, ct);
        }
    }

    private static bool TryReadDecimal(JsonElement el, out decimal value)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out value))
            return true;

        if (el.ValueKind == JsonValueKind.String &&
            decimal.TryParse(el.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
            return true;

        value = 0;
        return false;
    }

    private static void ParseSide(
        JsonElement data,
        string primaryProp,
        string fallbackProp,
        out decimal maxWallUsd,
        out decimal maxWallPrice,
        out decimal totalUsd)
    {
        maxWallUsd = 0;
        maxWallPrice = 0;
        totalUsd = 0;

        if (!data.TryGetProperty(primaryProp, out var levels) &&
            !data.TryGetProperty(fallbackProp, out levels))
            return;

        if (levels.ValueKind != JsonValueKind.Array)
            return;

        foreach (var level in levels.EnumerateArray())
        {
            if (level.GetArrayLength() < 2)
                continue;

            if (TryReadDecimal(level[0], out var p) && TryReadDecimal(level[1], out var q))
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
}