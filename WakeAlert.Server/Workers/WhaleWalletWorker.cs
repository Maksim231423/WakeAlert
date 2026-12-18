using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using WakeAlert.Server.Models;
using WakeAlert.Server.Services;

namespace WakeAlert.Server.Workers;

public sealed class WhaleWalletWorker(
    ServerDatabase database,
    IAlertDispatcher dispatcher,
    IHttpClientFactory httpClientFactory,
    ILogger<WhaleWalletWorker> logger) : BackgroundService
{
    private const decimal SatoshisPerBtc = 100_000_000m;
    private const decimal LamportsPerSol = 1_000_000_000m;
    private const decimal SunPerTrx = 1_000_000m;

    private static readonly Dictionary<string, string> EvmRpcUrls = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ETH"] = "https://ethereum-rpc.publicnode.com",
        ["BNB"] = "https://bsc-rpc.publicnode.com",
        ["BSC"] = "https://bsc-rpc.publicnode.com",
        ["MATIC"] = "https://polygon-bor-rpc.publicnode.com",
        ["POL"] = "https://polygon-bor-rpc.publicnode.com",
        ["ARB"] = "https://arbitrum-one-rpc.publicnode.com",
        ["AVAX"] = "https://avalanche-c-chain-rpc.publicnode.com"
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckAllWatchedWalletsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "WhaleWalletWorker cycle error");
            }

            await Task.Delay(TimeSpan.FromSeconds(25), stoppingToken);
        }
    }

    private async Task CheckAllWatchedWalletsAsync(CancellationToken ct)
    {
        var allRules = await database.GetAllActiveRulesAsync();
        var whaleRules = allRules
            .Where(r => r.AlertType == CloudAlertType.WhaleWalletMove && !string.IsNullOrWhiteSpace(r.WalletAddress))
            .ToList();

        if (whaleRules.Count == 0)
            return;

        // Группируем по (Монета + Адрес): один запрос на всех подписчиков этого кошелька
        var groups = whaleRules.GroupBy(r => (
            Coin: NormalizeCoin(r.Symbol),
            Address: r.WalletAddress.Trim()));

        foreach (var group in groups)
        {
            var (coin, address) = group.Key;
            try
            {
                if (IsBtcAddress(address, coin))
                {
                    await CheckBtcWalletAsync(address, group.ToList(), ct);
                }
                else if (address.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && address.Length == 42)
                {
                    await CheckEvmWalletAsync(coin, address, group.ToList(), ct);
                }
                else if (address.StartsWith('T') && address.Length == 34)
                {
                    await CheckTronWalletAsync(coin, address, group.ToList(), ct);
                }
                else if (string.Equals(coin, "SOL", StringComparison.OrdinalIgnoreCase) || address.Length is >= 32 and <= 44)
                {
                    await CheckSolanaWalletAsync(coin, address, group.ToList(), ct);
                }
                else
                {
                    logger.LogDebug("Unsupported wallet format for {Coin}: {Address}", coin, address);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(350), ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to check {Coin} wallet {Address}", coin, address);
            }
        }
    }

    // --- 1. BITCOIN (mempool.space — ловит транзакции мгновенно до подтверждения) ---
    private async Task CheckBtcWalletAsync(string address, List<CloudAlertRule> rules, CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("Mempool");
        using var response = await client.GetAsync($"api/address/{Uri.EscapeDataString(address)}/txs", ct);
        if (!response.IsSuccessStatusCode)
            return;

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            return;

        var latestTx = doc.RootElement[0];
        var latestTxId = latestTx.GetProperty("txid").GetString();
        if (string.IsNullOrWhiteSpace(latestTxId))
            return;

        var utcNow = DateTime.UtcNow;

        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule.LastSeenTxId))
            {
                await database.UpdateLastSeenTxAsync(rule.Id, latestTxId);
                logger.LogInformation("Initialized BTC baseline tx {TxId} for {Address}", latestTxId[..10], address);
                continue;
            }

            if (string.Equals(rule.LastSeenTxId, latestTxId, StringComparison.OrdinalIgnoreCase))
                continue;

            await database.UpdateLastSeenTxAsync(rule.Id, latestTxId);

            var (movedBtc, direction, confirmed) = AnalyzeBtcTransaction(latestTx, address);
            if (movedBtc < rule.TargetValue)
                continue;

            var shortAddr = ShortenAddress(address);
            var statusTag = confirmed ? "Confirmed" : "Mempool";
            var title = $"Whale {direction}: {movedBtc:N4} BTC";
            var message = $"Wallet {shortAddr} ({rule.Name}) • {statusTag} • tx {latestTxId[..10]}...";

            await database.MarkRuleTriggeredAsync(rule.Id, utcNow);
            await dispatcher.DispatchAsync(rule, title, message, ct);
        }
    }

    // --- 2. EVM (ETH, BNB, POL, ARB, AVAX через публичный JSON-RPC) ---
    private async Task CheckEvmWalletAsync(string coin, string address, List<CloudAlertRule> rules, CancellationToken ct)
    {
        var rpcUrl = EvmRpcUrls.TryGetValue(coin, out var url) ? url : EvmRpcUrls["ETH"];
        var client = httpClientFactory.CreateClient("BlockchainRpc");

        var body = $"{{\"jsonrpc\":\"2.0\",\"method\":\"eth_getBalance\",\"params\":[\"{address}\",\"latest\"],\"id\":1}}";
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var resp = await client.PostAsync(rpcUrl, content, ct);
        if (!resp.IsSuccessStatusCode)
            return;

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("result", out var resEl))
            return;

        var balance = ParseWeiHexToEther(resEl.GetString());
        await ProcessBalanceDeltaAsync(coin, address, balance, rules, ct);
    }

    // --- 3. SOLANA (публичный Solana Mainnet RPC) ---
    private async Task CheckSolanaWalletAsync(string coin, string address, List<CloudAlertRule> rules, CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("BlockchainRpc");
        var body = $"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"getBalance\",\"params\":[\"{address}\"]}}";
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var resp = await client.PostAsync("https://api.mainnet-beta.solana.com", content, ct);
        if (!resp.IsSuccessStatusCode)
            return;

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("result", out var resEl) ||
            !resEl.TryGetProperty("value", out var valEl))
            return;

        var balanceSol = valEl.GetInt64() / LamportsPerSol;
        await ProcessBalanceDeltaAsync(string.IsNullOrEmpty(coin) ? "SOL" : coin, address, balanceSol, rules, ct);
    }

    // --- 4. TRON (публичный TronGrid) ---
    private async Task CheckTronWalletAsync(string coin, string address, List<CloudAlertRule> rules, CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("BlockchainRpc");
        using var resp = await client.GetAsync($"https://api.trongrid.io/v1/accounts/{Uri.EscapeDataString(address)}", ct);
        if (!resp.IsSuccessStatusCode)
            return;

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("data", out var dataEl) ||
            dataEl.ValueKind != JsonValueKind.Array ||
            dataEl.GetArrayLength() == 0)
            return;

        var acc = dataEl[0];
        var sun = acc.TryGetProperty("balance", out var balEl) ? balEl.GetInt64() : 0L;
        await ProcessBalanceDeltaAsync(string.IsNullOrEmpty(coin) ? "TRX" : coin, address, sun / SunPerTrx, rules, ct);
    }

    private async Task ProcessBalanceDeltaAsync(
        string coin,
        string address,
        decimal currentBalance,
        List<CloudAlertRule> rules,
        CancellationToken ct)
    {
        var marker = $"bal:{currentBalance.ToString(CultureInfo.InvariantCulture)}";
        var utcNow = DateTime.UtcNow;

        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule.LastSeenTxId) ||
                !rule.LastSeenTxId.StartsWith("bal:", StringComparison.Ordinal) ||
                !decimal.TryParse(rule.LastSeenTxId[4..], NumberStyles.Any, CultureInfo.InvariantCulture, out var prevBalance))
            {
                await database.UpdateLastSeenTxAsync(rule.Id, marker);
                logger.LogInformation("Initialized {Coin} baseline balance {Balance:N4} for {Address}", coin, currentBalance, ShortenAddress(address));
                continue;
            }

            var diff = currentBalance - prevBalance;
            if (diff == 0)
                continue;

            await database.UpdateLastSeenTxAsync(rule.Id, marker);

            var absMoved = Math.Abs(diff);
            if (absMoved < rule.TargetValue)
                continue;

            var direction = diff > 0 ? "INFLOW" : "OUTFLOW";
            var title = $"Whale {direction}: {absMoved:N4} {coin}";
            var message = $"Wallet {ShortenAddress(address)} ({rule.Name}) • Balance: {currentBalance:N4} {coin}";

            await database.MarkRuleTriggeredAsync(rule.Id, utcNow);
            await dispatcher.DispatchAsync(rule, title, message, ct);
        }
    }

    private static decimal ParseWeiHexToEther(string? hexRaw)
    {
        if (string.IsNullOrWhiteSpace(hexRaw))
            return 0m;

        var hex = hexRaw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? hexRaw[2..] : hexRaw;
        if (string.IsNullOrEmpty(hex))
            return 0m;

        var wei = BigInteger.Parse("0" + hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var microEth = wei / 1_000_000_000_000;
        return (decimal)microEth / 1_000_000m;
    }

    private static bool IsBtcAddress(string address, string coin) =>
        string.Equals(coin, "BTC", StringComparison.OrdinalIgnoreCase) ||
        address.StartsWith("bc1", StringComparison.OrdinalIgnoreCase) ||
        ((address.StartsWith('1') || address.StartsWith('3')) && address.Length is >= 26 and <= 35);

    private static string NormalizeCoin(string? raw)
    {
        var clean = (raw ?? "BTC").Trim().Replace("/", "").ToUpperInvariant();
        if (clean.EndsWith("USDT", StringComparison.Ordinal) && clean.Length > 4)
            clean = clean[..^4];
        return string.IsNullOrWhiteSpace(clean) ? "BTC" : clean;
    }

    private static string ShortenAddress(string addr) =>
        addr.Length > 12 ? $"{addr[..6]}...{addr[^4..]}" : addr;

    private static (decimal MovedBtc, string Direction, bool Confirmed) AnalyzeBtcTransaction(
        JsonElement tx,
        string watchedAddress)
    {
        long sentSats = 0;
        long receivedSats = 0;

        if (tx.TryGetProperty("vin", out var vins) && vins.ValueKind == JsonValueKind.Array)
        {
            foreach (var vin in vins.EnumerateArray())
            {
                if (!vin.TryGetProperty("prevout", out var prevout) || prevout.ValueKind != JsonValueKind.Object)
                    continue;

                if (prevout.TryGetProperty("scriptpubkey_address", out var addrEl) &&
                    string.Equals(addrEl.GetString(), watchedAddress, StringComparison.OrdinalIgnoreCase) &&
                    prevout.TryGetProperty("value", out var valEl))
                {
                    sentSats += valEl.GetInt64();
                }
            }
        }

        if (tx.TryGetProperty("vout", out var vouts) && vouts.ValueKind == JsonValueKind.Array)
        {
            foreach (var vout in vouts.EnumerateArray())
            {
                if (vout.TryGetProperty("scriptpubkey_address", out var addrEl) &&
                    string.Equals(addrEl.GetString(), watchedAddress, StringComparison.OrdinalIgnoreCase) &&
                    vout.TryGetProperty("value", out var valEl))
                {
                    receivedSats += valEl.GetInt64();
                }
            }
        }

        bool confirmed = tx.TryGetProperty("status", out var statusEl) &&
                         statusEl.TryGetProperty("confirmed", out var confEl) &&
                         confEl.GetBoolean();

        if (sentSats > receivedSats)
            return ((sentSats - receivedSats) / SatoshisPerBtc, "OUTFLOW", confirmed);

        if (receivedSats > sentSats)
            return ((receivedSats - sentSats) / SatoshisPerBtc, "INFLOW", confirmed);

        return (sentSats / SatoshisPerBtc, "SELF-TRANSFER", confirmed);
    }
}