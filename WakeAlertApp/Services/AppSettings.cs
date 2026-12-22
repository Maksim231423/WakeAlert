using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace WakeAlertApp.Services;

public static class AppSettings
{
    public const int MinAlarmVolumePercent = 35;
    public const int MaxAlarmVolumePercent = 100;

    private const string AlarmVolumeKey = "alarm_volume_percent";
    private const string TermsAcceptedKey = "terms_accepted_v1";
    private const string DeviceIdKey = "cloud_device_id";
    private const string ServerUrlKey = "cloud_server_url";
    private const string FcmTokenKey = "cloud_fcm_token";
    private const string IsProKey = "entitlement_is_pro";
    private const string ProExpiresKey = "entitlement_pro_expires_utc";
    private const string RecoveryKeyPref = "entitlement_recovery_key";
    private const string MonthPriceKey = "billing_month_price_usd";
    private const string QuarterPriceKey = "billing_quarter_price_usd";

    public static int AlarmVolumePercent
    {
        get => Math.Clamp(
            Preferences.Default.Get(AlarmVolumeKey, MaxAlarmVolumePercent),
            MinAlarmVolumePercent,
            MaxAlarmVolumePercent);
        set => Preferences.Default.Set(
            AlarmVolumeKey,
            Math.Clamp(value, MinAlarmVolumePercent, MaxAlarmVolumePercent));
    }

    public static bool HasAcceptedTerms
    {
        get => Preferences.Default.Get(TermsAcceptedKey, false);
        set => Preferences.Default.Set(TermsAcceptedKey, value);
    }

    public static string DeviceId
    {
        get
        {
            var id = Preferences.Default.Get(DeviceIdKey, string.Empty);
            if (string.IsNullOrWhiteSpace(id))
            {
                id = $"and-{Guid.NewGuid():N}"[..16];
                Preferences.Default.Set(DeviceIdKey, id);
            }
            return id;
        }
    }

    public static string ServerBaseUrl
    {
        get => Preferences.Default.Get(ServerUrlKey, "http://127.0.0.1:5246").TrimEnd('/');
        set => Preferences.Default.Set(ServerUrlKey, (value ?? string.Empty).Trim().TrimEnd('/'));
    }

    public static string FcmToken
    {
        get => Preferences.Default.Get(FcmTokenKey, "pending-fcm-token");
        set => Preferences.Default.Set(FcmTokenKey, value ?? string.Empty);
    }

    public static DateTime? ProExpiresAtUtc
    {
        get
        {
            var ticks = Preferences.Default.Get(ProExpiresKey, 0L);
            return ticks > 0 ? new DateTime(ticks, DateTimeKind.Utc) : null;
        }
        set => Preferences.Default.Set(ProExpiresKey, value?.ToUniversalTime().Ticks ?? 0L);
    }

    public static string RecoveryKey
    {
        get => Preferences.Default.Get(RecoveryKeyPref, string.Empty);
        set => Preferences.Default.Set(RecoveryKeyPref, (value ?? string.Empty).Trim());
    }

    public static string MonthPriceUsd
    {
        get => Preferences.Default.Get(MonthPriceKey, "5.00");
        set => Preferences.Default.Set(MonthPriceKey, string.IsNullOrWhiteSpace(value) ? "5.00" : value.Trim());
    }

    public static string QuarterPriceUsd
    {
        get => Preferences.Default.Get(QuarterPriceKey, "12.00");
        set => Preferences.Default.Set(QuarterPriceKey, string.IsNullOrWhiteSpace(value) ? "12.00" : value.Trim());
    }

    public static bool IsPro
    {
        get
        {
            var expires = ProExpiresAtUtc;
            if (expires.HasValue)
                return expires.Value > DateTime.UtcNow;

            return Preferences.Default.Get(IsProKey, false);
        }
        set => Preferences.Default.Set(IsProKey, value);
    }

    public static void ApplyServerBillingStatus(
        bool isPro,
        DateTime? expiresAtUtc,
        string? recoveryKey,
        string? monthPriceUsd = null,
        string? quarterPriceUsd = null)
    {
        IsPro = isPro;
        ProExpiresAtUtc = isPro ? expiresAtUtc : null;
        if (!string.IsNullOrWhiteSpace(recoveryKey))
            RecoveryKey = recoveryKey;
        else if (!isPro)
            RecoveryKey = string.Empty;

        if (!string.IsNullOrWhiteSpace(monthPriceUsd))
            MonthPriceUsd = monthPriceUsd;
        if (!string.IsNullOrWhiteSpace(quarterPriceUsd))
            QuarterPriceUsd = quarterPriceUsd;
    }
}