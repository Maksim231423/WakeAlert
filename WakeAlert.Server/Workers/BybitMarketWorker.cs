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
            List<string> activeSymbols = [];

            void OnRulesChanged()
            {
                var updated = engine.GetSubscribedSymbols(CryptoExchange.Bybit, market);
                if (!updated.SequenceEqual(activeSymbols, StringComparer.OrdinalIgnoreCase))
                {
                    try { reloadCts.Cancel(); } catch { }
                }
            }

            engine.RulesChanged += OnRulesChanged;
            try
            {
                await engine.RefreshRulesAsync();
                activeSymbols = engine.GetSubscribedSymbols(CryptoExchange.Bybit, market);

                if (activeSymbols.Count == 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), reloadCts.Token);
                    continue;
                }

                await RunWebSocketSessionAsync(endpoint, market, activeSymbols, reloadCts.Token);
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

    private async Task RunWebSocketSessionAsync(
        Uri uri,
        MarketType market,
        List<string> symbols,
        CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        using var sendLock = new SemaphoreSlim(1, 1);
        var books = new ConcurrentDictionary<string, LocalBook>(StringComparer.OrdinalIgnoreCase);

        logger.LogInformation("Connecting to Bybit {Market} WS for: {Symbols}", market, string.Join(", ", symbols));
        await ws.ConnectAsync(uri, ct);
        logger.LogInformation("Bybit {Market} WS connected.", market);

        // Bybit Spot ограничивает до 10 args в одном subscribe-сообщении
        var allTopics = symbols
            .SelectMany(s => new[] { $"tickers.{s}", $"orderbook.50.{s}" })
            .ToList();

        foreach (var batch in allTopics.Chunk(10))
        {
            var payload = JsonSerializer.Serialize(new { op = "subscribe", args = batch });
            await SendTextAsync(ws, sendLock, payload, ct);
        }

        // Фоновый ping каждые 20 секунд (требование Bybit V5)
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
                        return;

                    messageStream.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                var json = Encoding.UTF8.GetString(messageStream.GetBuffer(), 0, (int)messageStream.Length);
                await ProcessBybitMessageAsync(market, json, books, ct);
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

    private async Task ProcessBybitMessageAsync(
        MarketType market,
        string json,
        ConcurrentDictionary<string, LocalBook> books,
        CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("topic", out var topicEl) ||
            !root.TryGetProperty("data", out var dataEl))
            return;

        var topic = topicEl.GetString() ?? string.Empty;
        var utcNow = DateTime.UtcNow;

        if (topic.StartsWith("tickers.", StringComparison.OrdinalIgnoreCase))
        {
            var symbol = topic["tickers.".Length..].ToUpperInvariant();
            if (dataEl.TryGetProperty("lastPrice", out var priceEl) &&
                decimal.TryParse(priceEl.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var price))
            {
                await engine.ProcessPriceTickAsync(CryptoExchange.Bybit, market, symbol, price, utcNow, ct);
            }
        }
        else if (topic.StartsWith("orderbook.", StringComparison.OrdinalIgnoreCase))
        {
            var lastDot = topic.LastIndexOf('.');
            if (lastDot < 0 || lastDot >= topic.Length - 1) return;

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

            // Оцениваем стакан не чаще раза в секунду на символ
            if ((utcNow - book.LastEvaluatedUtc) < TimeSpan.FromSeconds(1))
                return;

            book.LastEvaluatedUtc = utcNow;
            var metrics = ComputeTop20Metrics(book);
            await engine.ProcessOrderBookAsync(CryptoExchange.Bybit, market, symbol, metrics, utcNow, ct);
        }
    }

    private static void ApplyBookUpdates(JsonElement data, string prop, Dictionary<decimal, decimal> side)
    {
        if (!data.TryGetProperty(prop, out var levels) || levels.ValueKind != JsonValueKind.Array)
            return;

        foreach (var level in levels.EnumerateArray())
        {
            if (level.GetArrayLength() < 2)
                continue;

            if (decimal.TryParse(level[0].GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var p) &&
                decimal.TryParse(level[1].GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var q))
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