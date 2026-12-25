using System.Net.Http.Json;
using System.Text.Json;
using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public sealed record BillingStatusDto(
    bool IsPro,
    DateTime? ProExpiresAtUtc,
    string? RecoveryKey,
    string MonthPriceUsd,
    string QuarterPriceUsd,
    bool IsTestnet);

public sealed record CreatedInvoiceDto(
    long InvoiceId,
    string PayUrl,
    string AmountUsd,
    int DurationDays,
    bool IsTestnet);

public sealed record CheckedInvoiceDto(
    long InvoiceId,
    string Status,
    bool IsPro,
    DateTime? ProExpiresAtUtc,
    string? RecoveryKey);

public sealed record DonationWalletDto(
    string Network,
    string Tag,
    string Address);

public sealed record AppRemoteConfigDto(
    string MinAppVersion,
    string? UpdateUrl,
    string? SupportEmail,
    string? SupportTelegramUrl,
    bool ShowDonations,
    bool CryptoPayReady,
    bool IsTestnet,
    List<DonationWalletDto> Wallets,
    Dictionary<string, string>? ExchangeReferrals = null)
{
    public string? GetExchangeReferralUrl(CryptoExchange exchange)
    {
        if (ExchangeReferrals is null || ExchangeReferrals.Count == 0)
            return null;

        var key = exchange.ToString();
        foreach (var kv in ExchangeReferrals)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(kv.Value))
            {
                return kv.Value.Trim();
            }
        }

        return null;
    }
}

public sealed record DonationInvoiceDto(
    long InvoiceId,
    string PayUrl,
    string AmountUsd,
    bool IsTestnet);

public interface IBillingClient
{
    event EventHandler? PlanChanged;
    AppRemoteConfigDto? LastAppConfig { get; }
    Task<BillingStatusDto?> SyncStatusAsync(CancellationToken ct = default);
    Task<AppRemoteConfigDto?> GetAppConfigAsync(CancellationToken ct = default);
    Task<(CreatedInvoiceDto? Invoice, string? Error)> CreateInvoiceAsync(string planId, CancellationToken ct = default);
    Task<(CheckedInvoiceDto? Result, string? Error)> CheckInvoiceAsync(long invoiceId, CancellationToken ct = default);
    Task<(DonationInvoiceDto? Invoice, string? Error)> CreateDonationInvoiceAsync(decimal amountUsd, CancellationToken ct = default);
    Task<(BillingStatusDto? Status, string? Error)> RestoreByKeyAsync(string recoveryKey, CancellationToken ct = default);
    Task<bool> DevToggleProAsync(bool enablePro, CancellationToken ct = default);
}

public sealed class BillingClient : IBillingClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public event EventHandler? PlanChanged;
    public AppRemoteConfigDto? LastAppConfig { get; private set; }

    public async Task<BillingStatusDto?> SyncStatusAsync(CancellationToken ct = default)
    {
        try
        {
            var url = $"{AppSettings.ServerBaseUrl}/api/billing/status/{Uri.EscapeDataString(AppSettings.DeviceId)}";
            var dto = await _http.GetFromJsonAsync<BillingStatusDto>(url, JsonOptions, ct);
            if (dto is null)
                return null;

            bool prev = AppSettings.IsPro;
            AppSettings.ApplyServerBillingStatus(
                dto.IsPro,
                dto.ProExpiresAtUtc,
                dto.RecoveryKey,
                dto.MonthPriceUsd,
                dto.QuarterPriceUsd);

            if (prev != AppSettings.IsPro)
                PlanChanged?.Invoke(this, EventArgs.Empty);

            return dto;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WakeAlert Billing] SyncStatus error: {ex.Message}");
            return null;
        }
    }

    public async Task<AppRemoteConfigDto?> GetAppConfigAsync(CancellationToken ct = default)
    {
        try
        {
            var url = $"{AppSettings.ServerBaseUrl}/api/app/config";
            var dto = await _http.GetFromJsonAsync<AppRemoteConfigDto>(url, JsonOptions, ct);
            if (dto is not null)
            {
                LastAppConfig = dto;
                AppVersionGuard.RecordServerConfig(dto.MinAppVersion, dto.UpdateUrl);
            }
            return dto;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WakeAlert Config] GetAppConfig error: {ex.Message}");
            return null;
        }
    }

    public async Task<(CreatedInvoiceDto? Invoice, string? Error)> CreateInvoiceAsync(
        string planId,
        CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.PostAsJsonAsync(
                $"{AppSettings.ServerBaseUrl}/api/billing/create-invoice",
                new { DeviceId = AppSettings.DeviceId, PlanId = planId },
                ct);

            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (null, ExtractError(raw, $"HTTP {(int)resp.StatusCode}"));

            var dto = JsonSerializer.Deserialize<CreatedInvoiceDto>(raw, JsonOptions);
            return (dto, dto is null ? "Empty server response" : null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    public async Task<(CheckedInvoiceDto? Result, string? Error)> CheckInvoiceAsync(
        long invoiceId,
        CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(
                $"{AppSettings.ServerBaseUrl}/api/billing/check-invoice/{invoiceId}",
                ct);

            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (null, ExtractError(raw, $"HTTP {(int)resp.StatusCode}"));

            var dto = JsonSerializer.Deserialize<CheckedInvoiceDto>(raw, JsonOptions);
            if (dto is not null && dto.IsPro)
            {
                AppSettings.ApplyServerBillingStatus(true, dto.ProExpiresAtUtc, dto.RecoveryKey);
                PlanChanged?.Invoke(this, EventArgs.Empty);
            }

            return (dto, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    public async Task<(DonationInvoiceDto? Invoice, string? Error)> CreateDonationInvoiceAsync(
        decimal amountUsd,
        CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.PostAsJsonAsync(
                $"{AppSettings.ServerBaseUrl}/api/billing/create-donation",
                new { DeviceId = AppSettings.DeviceId, AmountUsd = amountUsd },
                ct);

            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (null, ExtractError(raw, $"HTTP {(int)resp.StatusCode}"));

            var dto = JsonSerializer.Deserialize<DonationInvoiceDto>(raw, JsonOptions);
            return (dto, dto is null ? "Empty server response" : null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    public async Task<(BillingStatusDto? Status, string? Error)> RestoreByKeyAsync(
        string recoveryKey,
        CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.PostAsJsonAsync(
                $"{AppSettings.ServerBaseUrl}/api/billing/restore",
                new { DeviceId = AppSettings.DeviceId, RecoveryKey = recoveryKey.Trim() },
                ct);

            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (null, ExtractError(raw, $"HTTP {(int)resp.StatusCode}"));

            var dto = JsonSerializer.Deserialize<BillingStatusDto>(raw, JsonOptions);
            if (dto is not null)
            {
                AppSettings.ApplyServerBillingStatus(
                    dto.IsPro,
                    dto.ProExpiresAtUtc,
                    dto.RecoveryKey,
                    dto.MonthPriceUsd,
                    dto.QuarterPriceUsd);
                PlanChanged?.Invoke(this, EventArgs.Empty);
            }

            return (dto, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    public async Task<bool> DevToggleProAsync(bool enablePro, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.PostAsJsonAsync(
                $"{AppSettings.ServerBaseUrl}/api/billing/dev-toggle",
                new { DeviceId = AppSettings.DeviceId, IsPro = enablePro },
                ct);

            if (!resp.IsSuccessStatusCode)
                return false;

            var dto = await resp.Content.ReadFromJsonAsync<BillingStatusDto>(JsonOptions, ct);
            if (dto is not null)
            {
                AppSettings.ApplyServerBillingStatus(
                    dto.IsPro,
                    dto.ProExpiresAtUtc,
                    dto.RecoveryKey,
                    dto.MonthPriceUsd,
                    dto.QuarterPriceUsd);
                PlanChanged?.Invoke(this, EventArgs.Empty);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ExtractError(string raw, string fallback)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return err.GetString() ?? fallback;
            if (doc.RootElement.TryGetProperty("detail", out var detail))
                return detail.GetString() ?? fallback;
        }
        catch
        {
        }
        return fallback;
    }
}