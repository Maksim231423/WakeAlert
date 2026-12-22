using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WakeAlert.Server.Services;

public sealed record CryptoPayInvoiceResult(
    long InvoiceId,
    string Status,
    string PayUrl);

public sealed class CryptoPayClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<CryptoPayClient> _logger;

    public CryptoPayClient(
        IHttpClientFactory httpClientFactory,
        IConfiguration config,
        ILogger<CryptoPayClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _config = config;
        _logger = logger;
    }

    public bool UseTestnet => _config.GetValue("CryptoPay:UseTestnet", true);
    public string ApiToken => (_config["CryptoPay:ApiToken"] ?? string.Empty).Trim();
    public string MonthPriceUsd => _config["CryptoPay:MonthPriceUsd"] ?? "5.00";
    public string QuarterPriceUsd => _config["CryptoPay:QuarterPriceUsd"] ?? "12.00";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiToken);

    private string BaseUrl => UseTestnet
        ? "https://testnet-pay.crypt.bot/api/"
        : "https://pay.crypt.bot/api/";

    public async Task<(CryptoPayInvoiceResult? Invoice, string? Error)> CreateInvoiceAsync(
        string amountUsd,
        string description,
        string payload,
        CancellationToken ct)
    {
        if (!IsConfigured)
            return (null, "CryptoPay ApiToken is not configured in appsettings.json");

        try
        {
            var client = CreateHttpClient();
            var body = new
            {
                currency_type = "fiat",
                fiat = "USD",
                amount = amountUsd,
                description,
                payload,
                expires_in = 1800
            };

            using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync(BaseUrl + "createInvoice", content, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            if (!root.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
            {
                var err = root.TryGetProperty("error", out var errEl) ? errEl.ToString() : raw;
                _logger.LogWarning("CryptoPay createInvoice failed: {Error}", err);
                return (null, $"CryptoPay error: {err}");
            }

            var res = root.GetProperty("result");
            var invoiceId = res.GetProperty("invoice_id").GetInt64();
            var status = res.TryGetProperty("status", out var st) ? st.GetString() ?? "active" : "active";

            // В актуальном Crypto Pay API ссылка лежит в bot_invoice_url (fallback на pay_url)
            var payUrl = res.TryGetProperty("bot_invoice_url", out var botUrl) && !string.IsNullOrWhiteSpace(botUrl.GetString())
                ? botUrl.GetString()!
                : (res.TryGetProperty("pay_url", out var legacyUrl) ? legacyUrl.GetString() ?? string.Empty : string.Empty);

            return (new CryptoPayInvoiceResult(invoiceId, status, payUrl), null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CryptoPay createInvoice exception");
            return (null, ex.Message);
        }
    }

    public async Task<string?> GetInvoiceStatusAsync(long invoiceId, CancellationToken ct)
    {
        if (!IsConfigured)
            return null;

        try
        {
            var client = CreateHttpClient();
            using var resp = await client.GetAsync($"{BaseUrl}getInvoices?invoice_ids={invoiceId}", ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
                return null;

            var items = root.GetProperty("result").GetProperty("items");
            if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
                return null;

            return items[0].TryGetProperty("status", out var st) ? st.GetString() : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CryptoPay getInvoices failed for #{InvoiceId}", invoiceId);
            return null;
        }
    }

    public bool VerifyWebhookSignature(string rawBody, string? signatureHeader)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(signatureHeader))
            return false;

        var secretKey = SHA256.HashData(Encoding.UTF8.GetBytes(ApiToken));
        using var hmac = new HMACSHA256(secretKey);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(rawBody));
        var computedHex = Convert.ToHexString(hash).ToLowerInvariant();

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(computedHex),
            Encoding.UTF8.GetBytes(signatureHeader.Trim().ToLowerInvariant()));
    }

    private HttpClient CreateHttpClient()
    {
        var client = _httpClientFactory.CreateClient("CryptoPay");
        client.DefaultRequestHeaders.Remove("Crypto-Pay-API-Token");
        client.DefaultRequestHeaders.Add("Crypto-Pay-API-Token", ApiToken);
        return client;
    }
}