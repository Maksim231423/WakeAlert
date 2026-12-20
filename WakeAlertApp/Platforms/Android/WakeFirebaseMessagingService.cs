using Android.App;
using Firebase.Messaging;
using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

[Service(Exported = false)]
[IntentFilter(["com.google.firebase.MESSAGING_EVENT"])]
public sealed class WakeFirebaseMessagingService : FirebaseMessagingService
{
    public override void OnNewToken(string token)
    {
        base.OnNewToken(token);

        if (string.IsNullOrWhiteSpace(token))
            return;

        AppSettings.FcmToken = token;
        System.Diagnostics.Debug.WriteLine($"[WakeAlert FCM] OnNewToken: {token[..Math.Min(16, token.Length)]}...");

        _ = Task.Run(async () =>
        {
            var client = IPlatformApplication.Current?.Services.GetService<ICloudAlertClient>()
                         ?? new CloudAlertClient();
            await client.RegisterDeviceAsync().ConfigureAwait(false);
        });
    }

    public override void OnMessageReceived(RemoteMessage message)
    {
        base.OnMessageReceived(message);

        if (!AppSettings.HasAcceptedTerms)
            return;

        var data = message.Data;
        if (data is null || data.Count == 0)
            return;

        data.TryGetValue("type", out var pushType);
        if (!string.IsNullOrEmpty(pushType) &&
            !string.Equals(pushType, "alarm", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (data.TryGetValue("ruleId", out var ruleIdStr) &&
            int.TryParse(ruleIdStr, out var serverRuleId) &&
            serverRuleId > 0)
        {
            try
            {
                var repo = IPlatformApplication.Current?.Services.GetService<IRuleRepository>()
                           ?? new SqliteRuleRepository();
                var localRules = repo.GetAllAsync().GetAwaiter().GetResult();
                var localRule = localRules.FirstOrDefault(r =>
                    r.SourceType == RuleSourceType.CloudCrypto &&
                    CloudRuleConfig.FromJson(r.CloudConfigJson)?.ServerRuleId == serverRuleId);

                if (localRule is not null && !localRule.IsEnabled)
                {
                    System.Diagnostics.Debug.WriteLine($"[WakeAlert FCM] Ignored push for locally disabled rule #{serverRuleId}");
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WakeAlert FCM] Local rule check skipped: {ex.Message}");
            }
        }

        data.TryGetValue("title", out var title);
        data.TryGetValue("message", out var body);
        data.TryGetValue("soundId", out var soundId);

        string? exchangePackage = null;
        if (data.TryGetValue("exchange", out var exchangeStr) &&
            Enum.TryParse<CryptoExchange>(exchangeStr, ignoreCase: true, out var parsedExchange))
        {
            exchangePackage = ExchangeCatalog.ResolveInstalledPackageName(parsedExchange, pkg =>
            {
                try
                {
                    PackageManager?.GetApplicationIcon(pkg);
                    return true;
                }
                catch
                {
                    return false;
                }
            });
        }

        System.Diagnostics.Debug.WriteLine($"[WakeAlert FCM] Push received -> {title} | {body}");

        var payload = new AlarmPayload
        {
            Title = string.IsNullOrWhiteSpace(title) ? LocalizationManager.Instance["AppTitle"] : title,
            Message = body ?? string.Empty,
            Source = AlarmSource.CloudCryptoPush,
            PackageName = exchangePackage,
            SoundId = string.IsNullOrWhiteSpace(soundId) ? null : soundId
        };

        SirenForegroundService.StartSiren(this, payload);
    }
}