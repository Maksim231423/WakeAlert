using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Android;
using Android.App;
using Android.Service.Notification;
using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

[Service(
    Label = "WakeAlert Notification Listener",
    Exported = true,
    Permission = Manifest.Permission.BindNotificationListenerService)]
[IntentFilter(["android.service.notification.NotificationListenerService"])]
public sealed class WakeNotificationListenerService : NotificationListenerService
{
    // Хранит хэш содержимого только пока уведомление висит в шторке (защита от перерисовки Telegram)
    private static readonly ConcurrentDictionary<string, string> ActiveShadeHashes = new();

    private readonly SqliteRuleRepository _fallbackRepository = new();

    public override void OnListenerConnected()
    {
        base.OnListenerConnected();
        System.Diagnostics.Debug.WriteLine("[WakeAlert] NotificationListener CONNECTED");
    }

    public override void OnListenerDisconnected()
    {
        base.OnListenerDisconnected();
        ActiveShadeHashes.Clear();
        System.Diagnostics.Debug.WriteLine("[WakeAlert] NotificationListener DISCONNECTED");
    }

    public override void OnNotificationRemoved(StatusBarNotification? sbn)
    {
        base.OnNotificationRemoved(sbn);
        if (!string.IsNullOrEmpty(sbn?.Key))
        {
            ActiveShadeHashes.TryRemove(sbn.Key, out _);
        }
    }

    public override void OnNotificationPosted(StatusBarNotification? sbn)
    {
        if (sbn is null || !AppSettings.HasAcceptedTerms)
            return;

        if (string.Equals(sbn.PackageName, PackageName, StringComparison.OrdinalIgnoreCase))
            return;

        var notification = sbn.Notification;
        if (notification is null || sbn.IsOngoing)
            return;

        if ((notification.Flags & NotificationFlags.GroupSummary) != 0)
            return;

        var extras = notification.Extras;
        var title = extras?.GetCharSequence(Notification.ExtraTitle) ?? string.Empty;
        var text = extras?.GetCharSequence(Notification.ExtraBigText)
                   ?? extras?.GetCharSequence(Notification.ExtraText)
                   ?? string.Empty;

        // Если в шторке накопилось несколько сообщений от одного чата,
        // Telegram кладёт свежее сообщение в ExtraTextLines
        var textLines = extras?.GetCharSequenceArray(Notification.ExtraTextLines);
        if (textLines is { Length: > 0 })
        {
            var latestLine = textLines[^1];
            if (!string.IsNullOrWhiteSpace(latestLine) &&
                !text.Contains(latestLine, StringComparison.OrdinalIgnoreCase))
            {
                text = string.IsNullOrWhiteSpace(text)
                    ? latestLine
                    : $"{text}\n{latestLine}";
            }
        }

        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(text))
            return;

        var packageName = sbn.PackageName ?? string.Empty;
        var notifKey = !string.IsNullOrEmpty(sbn.Key) ? sbn.Key : packageName;

        // Игнорируем только если ЭТО ЖЕ уведомление в шторке перерисовалось с тем же текстом
        var contentHash = ComputeHash($"{packageName}|{title.Trim()}|{text.Trim()}");
        if (ActiveShadeHashes.TryGetValue(notifKey, out var previousHash) &&
            string.Equals(previousHash, contentHash, StringComparison.Ordinal))
        {
            System.Diagnostics.Debug.WriteLine($"[WakeAlert] Skipped redraw: {packageName} | {title}");
            return;
        }

        ActiveShadeHashes[notifKey] = contentHash;

        System.Diagnostics.Debug.WriteLine($"[WakeAlert] Incoming: pkg={packageName} | title={title} | text={text}");
        _ = EvaluateAndTriggerAsync(packageName, title, text, DateTime.UtcNow);
    }

    private static string ComputeHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }

    private async Task EvaluateAndTriggerAsync(string packageName, string title, string body, DateTime utcNow)
    {
        try
        {
            var repository = IPlatformApplication.Current?.Services.GetService<IRuleRepository>()
                             ?? _fallbackRepository;

            var rules = await repository.GetActiveNotificationRulesAsync().ConfigureAwait(false);
            if (rules.Count == 0)
            {
                System.Diagnostics.Debug.WriteLine("[WakeAlert] No active rules in SQLite");
                return;
            }

            var localNow = DateTime.Now;

            foreach (var rule in rules)
            {
                if (!RuleMatcher.IsMatch(rule, packageName, title, body, localNow, utcNow))
                    continue;

                System.Diagnostics.Debug.WriteLine($"[WakeAlert] MATCH rule #{rule.Id} ({rule.Name}) -> starting siren");

                await repository.MarkTriggeredAsync(rule.Id, utcNow).ConfigureAwait(false);

                var payload = new AlarmPayload
                {
                    Title = string.IsNullOrWhiteSpace(title) ? rule.Name : title,
                    Message = body,
                    Source = AlarmSource.NotificationListener,
                    PackageName = packageName,
                    SoundId = rule.SoundId
                };

                SirenForegroundService.StartSiren(this, payload);
                break;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WakeAlert Listener ERROR] {ex}");
        }
    }
}