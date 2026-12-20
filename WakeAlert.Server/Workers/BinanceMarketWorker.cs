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
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await engine.RefreshRulesAsync(force: true);

        await Task.WhenAll(
            RunMarketLoopAsync(MarketType.Spot, keepDefaultBtc: true, stoppingToken),
            RunMarketLoopAsync(MarketType.Futures, keepDefaultBtc: false, stoppingToken));
    }

    private async Task RunMarketLoopAsync(MarketType market, bool keepDefaultBtc, CancellationToken stoppingToken)
    {
        var baseWs = market == MarketType.Futures
            ? "wss://fstream.binance.com/stream?streams="
            : "wss://stream.binance.com:9443/stream?streams=";

        var depthSuffix = market == MarketType.Futures ? "@depth20@500ms" : "@depth20@1000ms";

        while (!stoppingToken.IsCancellationRequested)
        {
            using var reloadCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            List<string> activeSymbols = [];

            void OnRulesChanged()
            {
                var updated = BuildDesiredSymbols(market, keepDefaultBtc);
                if (!updated.SequenceEqual(activeSymbols, StringComparer.OrdinalIgnoreCase))
                {
                    try { reloadCts.Cancel(); } catch { }
                }
            }

            engine.RulesChanged += OnRulesChanged;
            try
            {
                await engine.RefreshRulesAsync();
                activeSymbols = BuildDesiredSymbols(market, keepDefaultBtc);

                if (activeSymbols.Count == 0)
                {
                    // Нет активных правил для этого рынка — ждём события создания правила
                    await Task.Delay(TimeSpan.FromSeconds(10), reloadCts.Token);
                    continue;
                }

                var streamQuery = string.Join(
                    "/",
                    activeSymbols.SelectMany(s =>
                    {
                        var lower = s.ToLowerInvariant();
                        return new[] { $"{lower}@miniTicker", $"{lower}{depthSuffix}" };
                    }));

                var uri = new Uri(baseWs + streamQuery);
                await RunWebSocketSessionAsync(uri, market, activeSymbols, reloadCts.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // Переподписка при изменении списка монет
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is WebSocketException or IOException)
            {
                logger.LogWarning("Binance {Market} WS disconnected ({Message}). Reconnecting in 5s...", market, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Binance {Market} WebSocket error. Reconnecting in 5s...", market);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            finally
            {
                engine.RulesChanged -= OnRulesChanged;
            }
        }
    }

    private List<string> BuildDesiredSymbols(MarketType market, bool keepDefaultBtc)
    {
        var symbols = engine.GetSubscribedSymbols(CryptoExchange.Binance, market);
        if (symbols.Count == 0 && keepDefaultBtc)
            symbols.Add("BTCUSDT");
        return symbols;
    }

    private async Task RunWebSocketSessionAsync(
        Uri uri,
        MarketType market,
        List<string> symbols,
        CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

        logger.LogInformation("Connecting to Binance {Market} WS for: {Symbols}", market, string.Join(", ", symbols));
        await ws.ConnectAsync(uri, ct);
        logger.LogInformation("Binance {Market} WS connected.", market);

        var buffer = new byte[16 * 1024];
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
            await ProcessBinanceMessageAsync(market, json, ct);
        }
    }

    private async Task ProcessBinanceMessageAsync(MarketType market, string json, CancellationToken ct)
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
                decimal.TryParse(closeEl.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var price))
            {
                await engine.ProcessPriceTickAsync(CryptoExchange.Binance, market, symbol, price, utcNow, ct);
            }
        }
        else if (stream.Contains("@depth20", StringComparison.OrdinalIgnoreCase))
        {
            // Spot отдаёт "bids"/"asks", Futures (fstream) — "b"/"a"
            ParseSide(dataEl, "bids", "b", out var maxBidUsd, out var maxBidPrice, out var totalBidsUsd);
            ParseSide(dataEl, "asks", "a", out var maxAskUsd, out var maxAskPrice, out var totalAsksUsd);

            var metrics = new OrderBookMetrics(
                maxBidUsd, maxBidPrice, totalBidsUsd,
                maxAskUsd, maxAskPrice, totalAsksUsd);

            await engine.ProcessOrderBookAsync(CryptoExchange.Binance, market, symbol, metrics, utcNow, ct);
        }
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
}