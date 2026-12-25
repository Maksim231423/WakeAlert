using SQLite;

namespace WakeAlert.Server.Models;

[Table("ProSubscriptions")]
public sealed class ProSubscription
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed(Unique = true)]
    public string RecoveryKey { get; set; } = string.Empty;

    [Indexed]
    public string ActiveDeviceId { get; set; } = string.Empty;

    public DateTime ExpiresAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

[Table("PaymentInvoices")]
public sealed class PaymentInvoice
{
    [PrimaryKey]
    public long InvoiceId { get; set; }

    [Indexed]
    public string DeviceId { get; set; } = string.Empty;

    public string PlanId { get; set; } = "pro_1m";
    public int DurationDays { get; set; } = 30;
    public string AmountUsd { get; set; } = "5.00";
    public string PayUrl { get; set; } = string.Empty;
    public string Status { get; set; } = "active"; // active | paid | expired
    public string? GrantedRecoveryKey { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? PaidAtUtc { get; set; }
}

public sealed record BillingStatusResponse(
    bool IsPro,
    DateTime? ProExpiresAtUtc,
    string? RecoveryKey,
    string MonthPriceUsd,
    string QuarterPriceUsd,
    bool IsTestnet);

public sealed record CreateInvoiceRequest(
    string DeviceId,
    string PlanId = "pro_1m");

public sealed record CreateInvoiceResponse(
    long InvoiceId,
    string PayUrl,
    string AmountUsd,
    int DurationDays,
    bool IsTestnet);

public sealed record CheckInvoiceResponse(
    long InvoiceId,
    string Status,
    bool IsPro,
    DateTime? ProExpiresAtUtc,
    string? RecoveryKey);

public sealed record RestoreKeyRequest(
    string DeviceId,
    string RecoveryKey);

public sealed record DevToggleProRequest(
    string DeviceId,
    bool IsPro);

public sealed class DonationWalletConfig
{
    public string Network { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
}

public sealed record AppRemoteConfigResponse(
    string MinAppVersion,
    string? UpdateUrl,
    string? SupportEmail,
    string? SupportTelegramUrl,
    bool ShowDonations,
    bool CryptoPayReady,
    bool IsTestnet,
    List<DonationWalletConfig> Wallets,
    Dictionary<string, string> ExchangeReferrals);

public sealed record CreateDonationInvoiceRequest(
    string DeviceId,
    decimal AmountUsd);

public sealed record CreateDonationInvoiceResponse(
    long InvoiceId,
    string PayUrl,
    string AmountUsd,
    bool IsTestnet);

public sealed record CreateBetaKeyRequest(int Days = 30);

public sealed record CreateBetaKeyResponse(
    string RecoveryKey,
    DateTime ExpiresAtUtc,
    int Days);