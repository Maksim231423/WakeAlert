using System.Globalization;
using System.Security.Cryptography;
using WakeAlert.Server.Models;

namespace WakeAlert.Server.Services;

public sealed class BillingService(
    BillingStore store,
    ServerDatabase serverDb,
    CryptoPayClient cryptoPay,
    IConfiguration config,
    ILogger<BillingService> logger)
{
    private const string KeyAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // без 0/O/1/I
    private readonly SemaphoreSlim _fulfillLock = new(1, 1);

    public async Task<BillingStatusResponse> GetStatusAsync(string deviceId)
    {
        deviceId = deviceId.Trim();
        var sub = await store.GetActiveSubscriptionForDeviceAsync(deviceId);
        bool isPro = sub is not null;

        await SyncDeviceFlagAsync(deviceId, isPro);

        return new BillingStatusResponse(
            IsPro: isPro,
            ProExpiresAtUtc: sub?.ExpiresAtUtc,
            RecoveryKey: sub?.RecoveryKey,
            MonthPriceUsd: cryptoPay.MonthPriceUsd,
            QuarterPriceUsd: cryptoPay.QuarterPriceUsd,
            IsTestnet: cryptoPay.UseTestnet);
    }

    public async Task<bool> IsDeviceProAsync(string deviceId)
    {
        var sub = await store.GetActiveSubscriptionForDeviceAsync(deviceId.Trim());
        return sub is not null;
    }

    public async Task<(CreateInvoiceResponse? Data, string? Error)> CreateInvoiceAsync(
        string deviceId,
        string planId,
        CancellationToken ct)
    {
        deviceId = deviceId.Trim();
        var (amountUsd, days, title) = ResolvePlan(planId);

        var (created, error) = await cryptoPay.CreateInvoiceAsync(
            amountUsd,
            title,
            payload: $"{deviceId}|{planId}",
            ct);

        if (created is null)
            return (null, error ?? "Failed to create invoice");

        await store.SaveInvoiceAsync(new PaymentInvoice
        {
            InvoiceId = created.InvoiceId,
            DeviceId = deviceId,
            PlanId = planId,
            DurationDays = days,
            AmountUsd = amountUsd,
            PayUrl = created.PayUrl,
            Status = created.Status,
            CreatedAtUtc = DateTime.UtcNow
        });

        logger.LogInformation("Invoice #{InvoiceId} created for {DeviceId} | {PlanId} (${Amount})",
            created.InvoiceId, deviceId, planId, amountUsd);

        return (new CreateInvoiceResponse(
            created.InvoiceId,
            created.PayUrl,
            amountUsd,
            days,
            cryptoPay.UseTestnet), null);
    }

    public async Task<(CheckInvoiceResponse? Data, string? Error)> CheckAndFulfillInvoiceAsync(
        long invoiceId,
        CancellationToken ct)
    {
        var invoice = await store.GetInvoiceAsync(invoiceId);
        if (invoice is null)
            return (null, "Invoice not found");

        if (string.Equals(invoice.Status, "paid", StringComparison.OrdinalIgnoreCase))
        {
            var current = await store.GetActiveSubscriptionForDeviceAsync(invoice.DeviceId);
            return (new CheckInvoiceResponse(
                invoiceId, "paid", current is not null, current?.ExpiresAtUtc, current?.RecoveryKey ?? invoice.GrantedRecoveryKey), null);
        }

        var remoteStatus = await cryptoPay.GetInvoiceStatusAsync(invoiceId, ct);
        if (string.IsNullOrWhiteSpace(remoteStatus))
            return (new CheckInvoiceResponse(invoiceId, invoice.Status, false, null, null), null);

        if (string.Equals(remoteStatus, "paid", StringComparison.OrdinalIgnoreCase))
        {
            var sub = await FulfillPaidInvoiceAsync(invoice);
            return (new CheckInvoiceResponse(invoiceId, "paid", true, sub.ExpiresAtUtc, sub.RecoveryKey), null);
        }

        if (!string.Equals(remoteStatus, invoice.Status, StringComparison.OrdinalIgnoreCase))
        {
            invoice.Status = remoteStatus;
            await store.SaveInvoiceAsync(invoice);
        }

        return (new CheckInvoiceResponse(invoiceId, remoteStatus, false, null, null), null);
    }

    public async Task MarkInvoicePaidFromWebhookAsync(long invoiceId)
    {
        var invoice = await store.GetInvoiceAsync(invoiceId);
        if (invoice is null || string.Equals(invoice.Status, "paid", StringComparison.OrdinalIgnoreCase))
            return;

        await FulfillPaidInvoiceAsync(invoice);
    }

    public async Task<(BillingStatusResponse? Status, string? Error)> RestoreByKeyAsync(
        string deviceId,
        string rawKey)
    {
        deviceId = deviceId.Trim();
        var normalizedKey = NormalizeRecoveryKey(rawKey);
        if (string.IsNullOrWhiteSpace(normalizedKey))
            return (null, "Invalid recovery key format");

        var sub = await store.GetSubscriptionByKeyAsync(normalizedKey);
        if (sub is null)
            return (null, "Recovery key not found");

        if (sub.ExpiresAtUtc <= DateTime.UtcNow)
            return (null, "Subscription for this key has expired");

        var oldDeviceId = sub.ActiveDeviceId;
        sub.ActiveDeviceId = deviceId;
        await store.SaveSubscriptionAsync(sub);

        // Отвязываем старое устройство (1 активное устройство на ключ)
        if (!string.IsNullOrWhiteSpace(oldDeviceId) &&
            !string.Equals(oldDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
        {
            await SyncDeviceFlagAsync(oldDeviceId, false);
        }

        await SyncDeviceFlagAsync(deviceId, true);

        logger.LogInformation("Recovery key {Key} transferred from {OldDevice} to {NewDevice}",
            normalizedKey, oldDeviceId, deviceId);

        return (new BillingStatusResponse(
            IsPro: true,
            ProExpiresAtUtc: sub.ExpiresAtUtc,
            RecoveryKey: sub.RecoveryKey,
            MonthPriceUsd: cryptoPay.MonthPriceUsd,
            QuarterPriceUsd: cryptoPay.QuarterPriceUsd,
            IsTestnet: cryptoPay.UseTestnet), null);
    }

    public async Task<BillingStatusResponse> DevSetProAsync(string deviceId, bool enablePro)
    {
        deviceId = deviceId.Trim();
        var existing = await store.GetLatestSubscriptionForDeviceAsync(deviceId);

        if (enablePro)
        {
            if (existing is null)
            {
                existing = new ProSubscription
                {
                    RecoveryKey = GenerateRecoveryKey(),
                    ActiveDeviceId = deviceId,
                    ExpiresAtUtc = DateTime.UtcNow.AddDays(30)
                };
            }
            else
            {
                existing.ExpiresAtUtc = DateTime.UtcNow.AddDays(30);
            }
            await store.SaveSubscriptionAsync(existing);
        }
        else if (existing is not null)
        {
            existing.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            await store.SaveSubscriptionAsync(existing);
        }

        return await GetStatusAsync(deviceId);
    }

    public AppRemoteConfigResponse GetAppConfig()
    {
        var wallets = config.GetSection("App:Donations").Get<List<DonationWalletConfig>>() ?? [];
        var cleanWallets = wallets
            .Where(w => !string.IsNullOrWhiteSpace(w.Network) && !string.IsNullOrWhiteSpace(w.Address))
            .ToList();

        var rawReferrals = config.GetSection("App:ExchangeReferrals")
            .Get<Dictionary<string, string>>() ?? new Dictionary<string, string>();
        var cleanReferrals = rawReferrals
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => kv.Key.Trim(), kv => kv.Value.Trim());

        return new AppRemoteConfigResponse(
            MinAppVersion: (config["App:MinAppVersion"] ?? "0.9.0").Trim(),
            UpdateUrl: config["App:UpdateUrl"]?.Trim(),
            SupportEmail: config["App:SupportEmail"]?.Trim(),
            SupportTelegramUrl: config["App:SupportTelegramUrl"]?.Trim(),
            ShowDonations: config.GetValue("App:ShowDonations", true),
            CryptoPayReady: cryptoPay.IsConfigured,
            IsTestnet: cryptoPay.UseTestnet,
            Wallets: cleanWallets,
            ExchangeReferrals: cleanReferrals);
    }

    public async Task<(CreateDonationInvoiceResponse? Data, string? Error)> CreateDonationInvoiceAsync(
        string deviceId,
        decimal amountUsd,
        CancellationToken ct)
    {
        var clamped = Math.Clamp(amountUsd, 1m, 500m);
        var amountStr = clamped.ToString("0.00", CultureInfo.InvariantCulture);

        var (created, error) = await cryptoPay.CreateInvoiceAsync(
            amountStr,
            $"WakeAlert Donation (${amountStr})",
            payload: $"donate|{deviceId.Trim()}",
            ct);

        if (created is null)
            return (null, error ?? "Failed to create donation invoice");

        logger.LogInformation("Donation invoice #{InvoiceId} created for {DeviceId} (${Amount})",
            created.InvoiceId, deviceId, amountStr);

        return (new CreateDonationInvoiceResponse(
            created.InvoiceId,
            created.PayUrl,
            amountStr,
            cryptoPay.UseTestnet), null);
    }

    public async Task<CreateBetaKeyResponse> CreateBetaKeyAsync(int days)
    {
        days = Math.Clamp(days, 1, 365);
        var sub = new ProSubscription
        {
            RecoveryKey = GenerateRecoveryKey(),
            ActiveDeviceId = string.Empty,
            ExpiresAtUtc = DateTime.UtcNow.AddDays(days)
        };

        await store.SaveSubscriptionAsync(sub);
        logger.LogWarning("BETA KEY CREATED | Key={Key} | Days={Days} | Until={Until:u}",
            sub.RecoveryKey, days, sub.ExpiresAtUtc);

        return new CreateBetaKeyResponse(sub.RecoveryKey, sub.ExpiresAtUtc, days);
    }

    private async Task<ProSubscription> FulfillPaidInvoiceAsync(PaymentInvoice invoice)
    {
        await _fulfillLock.WaitAsync();
        try
        {
            // Повторная проверка под локом (защита от двойного начисления при одновременном webhook + polling)
            var freshInvoice = await store.GetInvoiceAsync(invoice.InvoiceId);
            if (freshInvoice is not null && string.Equals(freshInvoice.Status, "paid", StringComparison.OrdinalIgnoreCase))
            {
                var already = await store.GetLatestSubscriptionForDeviceAsync(invoice.DeviceId);
                if (already is not null)
                    return already;
            }

            var existing = await store.GetLatestSubscriptionForDeviceAsync(invoice.DeviceId);
            var baseUtc = existing is not null && existing.ExpiresAtUtc > DateTime.UtcNow
                ? existing.ExpiresAtUtc
                : DateTime.UtcNow;

            if (existing is null)
            {
                existing = new ProSubscription
                {
                    RecoveryKey = GenerateRecoveryKey(),
                    ActiveDeviceId = invoice.DeviceId,
                    ExpiresAtUtc = baseUtc.AddDays(invoice.DurationDays)
                };
            }
            else
            {
                existing.ExpiresAtUtc = baseUtc.AddDays(invoice.DurationDays);
            }

            await store.SaveSubscriptionAsync(existing);

            invoice.Status = "paid";
            invoice.PaidAtUtc = DateTime.UtcNow;
            invoice.GrantedRecoveryKey = existing.RecoveryKey;
            await store.SaveInvoiceAsync(invoice);

            await SyncDeviceFlagAsync(invoice.DeviceId, true);

            logger.LogWarning("PRO ACTIVATED | Device={DeviceId} | Invoice=#{InvoiceId} | Key={Key} | Until={Until:u}",
                invoice.DeviceId, invoice.InvoiceId, existing.RecoveryKey, existing.ExpiresAtUtc);

            return existing;
        }
        finally
        {
            _fulfillLock.Release();
        }
    }

    private async Task SyncDeviceFlagAsync(string deviceId, bool isPro)
    {
        var dev = await serverDb.GetDeviceAsync(deviceId);
        if (dev is not null && dev.IsPro != isPro)
        {
            dev.IsPro = isPro;
            await serverDb.UpsertDeviceAsync(dev);
        }
    }

    private (string AmountUsd, int Days, string Title) ResolvePlan(string? planId)
    {
        if (string.Equals(planId, "pro_3m", StringComparison.OrdinalIgnoreCase))
            return (cryptoPay.QuarterPriceUsd, 90, "WakeAlert PRO — 3 Months (90 days)");

        return (cryptoPay.MonthPriceUsd, 30, "WakeAlert PRO — 1 Month (30 days)");
    }

    private static string GenerateRecoveryKey()
    {
        static string Segment()
        {
            var chars = new char[4];
            for (int i = 0; i < 4; i++)
                chars[i] = KeyAlphabet[RandomNumberGenerator.GetInt32(KeyAlphabet.Length)];
            return new string(chars);
        }

        return $"WAKE-{Segment()}-{Segment()}-{Segment()}";
    }

    private static string NormalizeRecoveryKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var clean = raw.Trim().ToUpperInvariant().Replace(" ", "");
        return clean.StartsWith("WAKE-", StringComparison.Ordinal) ? clean : string.Empty;
    }
}