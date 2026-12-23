using System.Text.Json;

namespace WakeAlertApp.Services;

public enum VersionGuardStatus
{
    Ok = 0,
    Outdated = 1,
    OfflineSyncRequired = 2
}

public static class AppVersionGuard
{
    private const string KeyMinVersion = "guard_min_app_version";
    private const string KeyUpdateUrl = "guard_update_url";
    private const string KeyLastSyncTicks = "guard_last_sync_utc_ticks";

    private static readonly TimeSpan OfflineGracePeriod = TimeSpan.FromHours(24);
    private static readonly TimeSpan BackgroundPingInterval = TimeSpan.FromHours(12);
    private static readonly HttpClient BackgroundHttp = new() { Timeout = TimeSpan.FromSeconds(8) };

    private static long _lastBackgroundAttemptTicks;
    private static int _pingInFlight;

    public static string CachedMinVersion => Preferences.Default.Get(KeyMinVersion, string.Empty);

    public static string? CachedUpdateUrl
    {
        get
        {
            var url = Preferences.Default.Get(KeyUpdateUrl, string.Empty);
            return string.IsNullOrWhiteSpace(url) ? null : url;
        }
    }

    public static DateTime? LastSyncUtc
    {
        get
        {
            var ticks = Preferences.Default.Get(KeyLastSyncTicks, 0L);
            return ticks > 0 ? new DateTime(ticks, DateTimeKind.Utc) : null;
        }
    }

    public static void RecordServerConfig(string? minAppVersion, string? updateUrl)
    {
        if (!string.IsNullOrWhiteSpace(minAppVersion))
            Preferences.Default.Set(KeyMinVersion, minAppVersion.Trim());

        if (!string.IsNullOrWhiteSpace(updateUrl))
            Preferences.Default.Set(KeyUpdateUrl, updateUrl.Trim());

        Preferences.Default.Set(KeyLastSyncTicks, DateTime.UtcNow.Ticks);
    }

    public static bool IsOutdated(string? minVersionRaw = null)
    {
        var raw = string.IsNullOrWhiteSpace(minVersionRaw) ? CachedMinVersion : minVersionRaw;
        if (string.IsNullOrWhiteSpace(raw) || !Version.TryParse(raw, out var min))
            return false;

        var current = AppInfo.Current.Version;
        var curTuple = (current.Major, current.Minor, Math.Max(0, current.Build));
        var minTuple = (min.Major, min.Minor, Math.Max(0, min.Build));
        return curTuple.CompareTo(minTuple) < 0;
    }

    public static bool IsOfflineGraceExpired()
    {
        var last = LastSyncUtc;
        if (last is null)
            return true;

        return (DateTime.UtcNow - last.Value) > OfflineGracePeriod;
    }

    public static VersionGuardStatus EvaluateLocalStatus()
    {
        if (IsOutdated())
            return VersionGuardStatus.Outdated;

        if (IsOfflineGraceExpired())
            return VersionGuardStatus.OfflineSyncRequired;

        return VersionGuardStatus.Ok;
    }

    public static bool IsBackgroundAlertAllowed() => EvaluateLocalStatus() == VersionGuardStatus.Ok;

    public static void TriggerBackgroundPingIfDue()
    {
        var now = DateTime.UtcNow;

        if (LastSyncUtc is DateTime synced && (now - synced) < BackgroundPingInterval)
            return;

        var lastAttempt = new DateTime(Interlocked.Read(ref _lastBackgroundAttemptTicks), DateTimeKind.Utc);
        if ((now - lastAttempt) < TimeSpan.FromMinutes(15))
            return;

        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            return;

        if (Interlocked.CompareExchange(ref _pingInFlight, 1, 0) != 0)
            return;

        Interlocked.Exchange(ref _lastBackgroundAttemptTicks, now.Ticks);

        _ = Task.Run(async () =>
        {
            try
            {
                using var resp = await BackgroundHttp.GetAsync($"{AppSettings.ServerBaseUrl}/api/app/config").ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return;

                var raw = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;

                string? minVer = root.TryGetProperty("minAppVersion", out var mv) ? mv.GetString() : null;
                string? updateUrl = root.TryGetProperty("updateUrl", out var uu) ? uu.GetString() : null;

                RecordServerConfig(minVer, updateUrl);
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _pingInFlight, 0);
            }
        });
    }
}