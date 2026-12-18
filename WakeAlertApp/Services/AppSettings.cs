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

    public static bool IsPro
    {
#if DEBUG
        get => Preferences.Default.Get(IsProKey, true);
#else
        get => Preferences.Default.Get(IsProKey, false);
#endif
        set => Preferences.Default.Set(IsProKey, value);
    }
}
