using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using WakeAlert.Server.Models;
using WakeAlert.Server.Services;

namespace WakeAlert.Server.Workers;

public sealed class BybitMarketWorker(
    MarketAlertEngine engine,
    ILogger<BybitMarketWorker> logger) : BackgroundService
{
    private sealed class LocalBook
    {
        public Dictionary<decimal, decimal> Bids { get; } = [];
        public Dictionary<decimal, decimal> Asks { get; } = [];
        public DateTime LastEvaluatedUtc { get; set; } = DateTime.MinValue;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await engine.RefreshRulesAsync(force: true);

        await Task.WhenAll(
            RunMarketLoopAsync(MarketType.Spot, stoppingToken),
            RunMarketLoopAsync(MarketType.Futures, stoppingToken));
    }

    private async Task RunMarketLoopAsync(MarketType market, CancellationToken stoppingToken)
    {
        var endpoint = market == MarketType.Futures
            ? new Uri("wss://stream.bybit.com/v5/public/linear")
            : new Uri("wss://stream.bybit.com/v5/public/spot");

        while (!stoppingToken.IsCancellationRequested)
        {
            using var reloadCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            List<string> activeTopics = [];

            void OnRulesChanged()
            {
                var updated = BuildDesiredTopics(market);
                if (!updated.SequenceEqual(activeTopics, StringComparer.OrdinalIgnoreCase))
                {
                    try { reloadCts.Cancel(); } catch { }
                }
            }

            engine.RulesChanged += OnRulesChanged;
            try
            {
                await engine.RefreshRulesAsync();
                activeTopics = BuildDesiredTopics(market);

                if (activeTopics.Count == 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), reloadCts.Token);
                    continue;
                }

                await RunWebSocketSessionAsync(endpoint, market, activeTopics, reloadCts.Token);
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
                logger.LogWarning("Bybit {Market} WS disconnected ({Message}). Reconnecting in 5s...", market, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Bybit {Market} WebSocket error. Reconnecting in 5s...", market);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            finally
            {
                engine.RulesChanged -= OnRulesChanged;
            }
        }
    }

    private List<string> BuildDesiredTopics(MarketType market)
    {
        var topics = new List<string>();
        foreach (var s in engine.GetSubscribedSymbols(CryptoExchange.Bybit, market))
        {
            topics.Add($"tickers.{s}");
            topics.Add($"orderbook.50.{s}");
        }

        if (market == MarketType.Futures)
        {
            foreach (var liqSym in engine.GetLiquidationSymbols(CryptoExchange.Bybit))
                topics.Add($"allLiquidation.{liqSym}");
        }

        return topics.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task RunWebSocketSessionAsync(
        Uri uri,
        MarketType market,
        List<string> allTopics,
        CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        using var sendLock = new SemaphoreSlim(1, 1);
        var books = new ConcurrentDictionary<string, LocalBook>(StringComparer.OrdinalIgnoreCase);

        logger.LogInformation("Connecting to Bybit {Market} WS ({Count} topics): {Topics}",
            market, allTopics.Count, string.Join(", ", allTopics));
        await ws.ConnectAsync(uri, ct);
        logger.LogInformation("Bybit {Market} WS connected.", market);

        foreach (var batch in allTopics.Chunk(10))
        {
            var payload = JsonSerializer.Serialize(new { op = "subscribe", args = batch });
            await SendTextAsync(ws, sendLock, payload, ct);
        }

        using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pingTask = Task.Run(async () =>
        {
            while (!pingCts.Token.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(20), pingCts.Token);
                    await SendTextAsync(ws, sendLock, "{\"op\":\"ping\"}", pingCts.Token);
                }
                catch
                {
                    break;
                }
            }
        }, pingCts.Token);

        int rawLiqLogged = 0;

        try
        {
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
                        logger.LogWarning("Bybit {Market} WS closed by server: {Status} {Desc}",
                            market, result.CloseStatus, result.CloseStatusDescription);
                        return;
                    }

                    messageStream.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                var json = Encoding.UTF8.GetString(messageStream.GetBuffer(), 0, (int)messageStream.Length);
                rawLiqLogged = await ProcessBybitMessageAsync(market, json, books, rawLiqLogged, ct);
            }
        }
        finally
        {
            pingCts.Cancel();
            try { await pingTask; } catch { }
        }
    }

    private static async Task SendTextAsync(ClientWebSocket ws, SemaphoreSlim sendLock, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await sendLock.WaitAsync(ct);
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
        }
        finally
        {
            sendLock.Release();
        }
    }

    private async Task<int> ProcessBybitMessageAsync(
        MarketType market,
        string json,
        ConcurrentDictionary<string, LocalBook> books,
        int rawLiqLogged,
        CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("op", out var opEl))
        {
            var op = opEl.GetString();
            if (string.Equals(op, "subscribe", StringComparison.OrdinalIgnoreCase))
            {
                var ok = root.TryGetProperty("success", out var sucEl) && sucEl.ValueKind == JsonValueKind.True;
                var msg = root.TryGetProperty("ret_msg", out var msgEl) ? msgEl.GetString() : string.Empty;
                if (ok)
                    logger.LogInformation("Bybit {Market} subscribe confirmed.", market);
                else
                    logger.LogWarning("Bybit {Market} subscribe FAILED: {Msg} | raw={Raw}", market, msg, json);
            }
            return rawLiqLogged;
        }

        if (!root.TryGetProperty("topic", out var topicEl) ||
            !root.TryGetProperty("data", out var dataEl))
            return rawLiqLogged;

        var topic = topicEl.GetString() ?? string.Empty;
        var utcNow = DateTime.UtcNow;

        if (topic.StartsWith("tickers.", StringComparison.OrdinalIgnoreCase))
        {
            var symbol = topic["tickers.".Length..].ToUpperInvariant();
            if (dataEl.TryGetProperty("lastPrice", out var priceEl) && TryReadDecimal(priceEl, out var price))
            {
                await engine.ProcessPriceTickAsync(CryptoExchange.Bybit, market, symbol, price, utcNow, ct);
            }
        }
        else if (topic.StartsWith("orderbook.", StringComparison.OrdinalIgnoreCase))
        {
            var lastDot = topic.LastIndexOf('.');
            if (lastDot < 0 || lastDot >= topic.Length - 1) return rawLiqLogged;

            var symbol = topic[(lastDot + 1)..].ToUpperInvariant();
            var updateType = root.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : "delta";
            var book = books.GetOrAdd(symbol, _ => new LocalBook());

            if (string.Equals(updateType, "snapshot", StringComparison.OrdinalIgnoreCase))
            {
                book.Bids.Clear();
                book.Asks.Clear();
            }

            ApplyBookUpdates(dataEl, "b", book.Bids);
            ApplyBookUpdates(dataEl, "a", book.Asks);

            if ((utcNow - book.LastEvaluatedUtc) < TimeSpan.FromSeconds(1))
                return rawLiqLogged;

            book.LastEvaluatedUtc = utcNow;
            var metrics = ComputeTop20Metrics(book);
            await engine.ProcessOrderBookAsync(CryptoExchange.Bybit, market, symbol, metrics, utcNow, ct);
        }
        else if (topic.StartsWith("allLiquidation.", StringComparison.OrdinalIgnoreCase))
        {
            if (rawLiqLogged < 3)
            {
                rawLiqLogged++;
                logger.LogInformation("Bybit Futures LIQ RAW #{Num}: {Raw}", rawLiqLogged, Truncate(json, 300));
            }

            var topicSymbol = topic["allLiquidation.".Length..].ToUpperInvariant();
            if (dataEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in dataEl.EnumerateArray())
                    await HandleBybitLiquidationItemAsync(item, topicSymbol, utcNow, ct);
            }
            else if (dataEl.ValueKind == JsonValueKind.Object)
            {
                await HandleBybitLiquidationItemAsync(dataEl, topicSymbol, utcNow, ct);
            }
        }

        return rawLiqLogged;
    }

    private async Task HandleBybitLiquidationItemAsync(
        JsonElement item,
        string fallbackSymbol,
        DateTime utcNow,
        CancellationToken ct)
    {
        var symbol = ReadString(item, "s", "symbol")?.ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(symbol))
            symbol = fallbackSymbol;

        var sideStr = ReadString(item, "S", "side");
        if (string.IsNullOrEmpty(sideStr))
            return;

        if (!TryReadPropDecimal(item, "p", "price", out var price) ||
            !TryReadPropDecimal(item, "v", "size", out var qty) ||
            price <= 0 || qty <= 0)
            return;

        // Bybit V5 allLiquidation: Buy = ликвидация ЛОНГА, Sell = ликвидация ШОРТА
        bool isLongLiquidated = string.Equals(sideStr, "Buy", StringComparison.OrdinalIgnoreCase);
        await engine.ProcessLiquidationAsync(CryptoExchange.Bybit, symbol, isLongLiquidated, price, qty, utcNow, ct);
    }

    private static string? ReadString(JsonElement obj, string primary, string fallback)
    {
        if (obj.TryGetProperty(primary, out var p) && p.ValueKind == JsonValueKind.String)
            return p.GetString();
        if (obj.TryGetProperty(fallback, out var f) && f.ValueKind == JsonValueKind.String)
            return f.GetString();
        return null;
    }

    private static bool TryReadPropDecimal(JsonElement obj, string primary, string fallback, out decimal value)
    {
        if (obj.TryGetProperty(primary, out var p) && TryReadDecimal(p, out value))
            return true;
        if (obj.TryGetProperty(fallback, out var f) && TryReadDecimal(f, out value))
            return true;
        value = 0;
        return false;
    }

    private static string Truncate(string s, int maxLen) =>
        s.Length <= maxLen ? s : s[..maxLen] + "...";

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

    private static void ApplyBookUpdates(JsonElement data, string prop, Dictionary<decimal, decimal> side)
    {
        if (!data.TryGetProperty(prop, out var levels) || levels.ValueKind != JsonValueKind.Array)
            return;

        foreach (var level in levels.EnumerateArray())
        {
            if (level.GetArrayLength() < 2)
                continue;

            if (TryReadDecimal(level[0], out var p) && TryReadDecimal(level[1], out var q))
            {
                if (q <= 0)
                    side.Remove(p);
                else
                    side[p] = q;
            }
        }
    }

    private static OrderBookMetrics ComputeTop20Metrics(LocalBook book)
    {
        decimal maxBidUsd = 0, maxBidPrice = 0, totalBidsUsd = 0;
        foreach (var (p, q) in book.Bids.OrderByDescending(x => x.Key).Take(20))
        {
            var usd = p * q;
            totalBidsUsd += usd;
            if (usd > maxBidUsd) { maxBidUsd = usd; maxBidPrice = p; }
        }

        decimal maxAskUsd = 0, maxAskPrice = 0, totalAsksUsd = 0;
        foreach (var (p, q) in book.Asks.OrderBy(x => x.Key).Take(20))
        {
            var usd = p * q;
            totalAsksUsd += usd;
            if (usd > maxAskUsd) { maxAskUsd = usd; maxAskPrice = p; }
        }

        return new OrderBookMetrics(maxBidUsd, maxBidPrice, totalBidsUsd, maxAskUsd, maxAskPrice, totalAsksUsd);
    }
}