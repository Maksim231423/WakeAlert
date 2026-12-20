using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Android;
using Android.App;
using Android.Content;
using Android.Service.Notification;
using Android.Telecom;
using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

[Service(
    Label = "WakeAlert Notification Listener",
    Exported = true,
    Permission = Manifest.Permission.BindNotificationListenerService)]
[IntentFilter(["android.service.notification.NotificationListenerService"])]
public sealed class WakeNotificationListenerService : NotificationListenerService
{
    private static readonly ConcurrentDictionary<string, string> ActiveShadeHashes = new();

    // Ключ уведомления входящего звонка, который сейчас держит включённой сирену (для авто-стопа)
    private static string? _activeCallSirenKey;
    private static bool _activeCallAutoStop;
    private static readonly object CallSirenLock = new();

    private static readonly string[] IncomingCallHints =
    [
        "incoming", "входящ", "вхідн", "calling", "звонит", "дзвонить", "телефонує",
        "voice call", "video call", "audio call", "аудиозвонок", "видеозвонок",
        "голосовой вызов", "відеодзвінок", "голосовий виклик"
    ];

    private static readonly string[] ActiveCallHints =
    [
        "ongoing call", "in call", "call in progress", "tap to return to call",
        "идёт вызов", "идет вызов", "активный вызов", "текущий вызов", "вернуться к вызову",
        "триває виклик", "активний виклик", "повернутися до виклику"
    ];

    private static readonly string[] MissedCallHints =
    [
        "missed", "пропущен", "пропущ"
    ];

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
        ClearTrackedCallSiren();
        System.Diagnostics.Debug.WriteLine("[WakeAlert] NotificationListener DISCONNECTED");
    }

    public override void OnNotificationRemoved(StatusBarNotification? sbn)
    {
        base.OnNotificationRemoved(sbn);
        if (string.IsNullOrEmpty(sbn?.Key))
            return;

        ActiveShadeHashes.TryRemove(sbn.Key, out _);

        // Звонок сброшен или завершён -> выключаем сирену, если она была запущена этим звонком
        if (ShouldAutoStopForKey(sbn.Key))
        {
            System.Diagnostics.Debug.WriteLine($"[WakeAlert Call] Notification removed ({sbn.Key}) -> auto-stopping siren");
            ClearTrackedCallSiren();
            SirenForegroundService.StopSiren(this);
        }
    }

    public override void OnNotificationPosted(StatusBarNotification? sbn)
    {
        if (sbn is null || !AppSettings.HasAcceptedTerms)
            return;

        if (string.Equals(sbn.PackageName, PackageName, StringComparison.OrdinalIgnoreCase))
            return;

        var notification = sbn.Notification;
        if (notification is null)
            return;

        if ((notification.Flags & NotificationFlags.GroupSummary) != 0)
            return;

        var packageName = sbn.PackageName ?? string.Empty;
        var notifKey = !string.IsNullOrEmpty(sbn.Key) ? sbn.Key : packageName;
        var (title, text, subText) = ExtractTexts(notification);
        var fullBody = string.IsNullOrWhiteSpace(subText)
            ? text
            : (string.IsNullOrWhiteSpace(text) ? subText : $"{text} {subText}");

        var defaultDialer = GetDefaultDialerPackage();

        // 1. Сначала проверяем входящие ЗВОНКИ (они почти всегда IsOngoing == true)
        if (IsCallNotification(notification, packageName, defaultDialer, title, fullBody))
        {
            // Если пользователь ответил на звонок, уведомление обновляется: появляется таймер разговора
            if (IsActiveConversation(notification, fullBody))
            {
                if (ShouldAutoStopForKey(notifKey))
                {
                    System.Diagnostics.Debug.WriteLine($"[WakeAlert Call] Call answered ({notifKey}) -> auto-stopping siren");
                    ClearTrackedCallSiren();
                    SirenForegroundService.StopSiren(this);
                }
                return;
            }

            if (IsMissedCall(title, fullBody))
            {
                // Пропущенный звонок — не активный вызов (пусть идёт в обычные уведомления, если не ongoing)
                if (sbn.IsOngoing) return;
            }
            else
            {
                var callHash = ComputeHash($"CALL|{packageName}|{title.Trim()}|{fullBody.Trim()}");
                if (ActiveShadeHashes.TryGetValue(notifKey, out var prevCallHash) &&
                    string.Equals(prevCallHash, callHash, StringComparison.Ordinal))
                {
                    return;
                }

                ActiveShadeHashes[notifKey] = callHash;
                var channelKind = CallChannelCatalog.ClassifyPackage(packageName, defaultDialer);
                System.Diagnostics.Debug.WriteLine($"[WakeAlert Call] Incoming ({channelKind}): pkg={packageName} | title={title} | text={fullBody}");

                _ = EvaluateCallAndTriggerAsync(notifKey, packageName, channelKind, title, fullBody, DateTime.UtcNow);
                return;
            }
        }

        // 2. Обычные уведомления (пропускаем постоянные фоновые плашки)
        if (sbn.IsOngoing)
            return;

        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(text))
            return;

        var contentHash = ComputeHash($"{packageName}|{title.Trim()}|{text.Trim()}");
        if (ActiveShadeHashes.TryGetValue(notifKey, out var previousHash) &&
            string.Equals(previousHash, contentHash, StringComparison.Ordinal))
        {
            return;
        }

        ActiveShadeHashes[notifKey] = contentHash;

        System.Diagnostics.Debug.WriteLine($"[WakeAlert] Incoming: pkg={packageName} | title={title} | text={text}");
        _ = EvaluateNotificationAndTriggerAsync(packageName, title, text, DateTime.UtcNow);
    }

    private string? GetDefaultDialerPackage()
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(23))
            {
                var tm = GetSystemService(Context.TelecomService) as TelecomManager;
                return tm?.DefaultDialerPackage;
            }
        }
        catch
        {
        }
        return null;
    }

    private static (string Title, string Text, string SubText) ExtractTexts(Notification notification)
    {
        var extras = notification.Extras;
        var title = extras?.GetCharSequence(Notification.ExtraTitle) ?? string.Empty;
        var text = extras?.GetCharSequence(Notification.ExtraBigText)
                   ?? extras?.GetCharSequence(Notification.ExtraText)
                   ?? string.Empty;
        var subText = extras?.GetCharSequence(Notification.ExtraSubText) ?? string.Empty;

        var textLines = extras?.GetCharSequenceArray(Notification.ExtraTextLines);
        if (textLines is { Length: > 0 })
        {
            var latestLine = textLines[^1];
            if (!string.IsNullOrWhiteSpace(latestLine) &&
                !text.Contains(latestLine, StringComparison.OrdinalIgnoreCase))
            {
                text = string.IsNullOrWhiteSpace(text) ? latestLine : $"{text}\n{latestLine}";
            }
        }

        return (title, text, subText);
    }

    private static bool IsCallNotification(
        Notification notification,
        string packageName,
        string? defaultDialer,
        string title,
        string body)
    {
        if (string.Equals(notification.Category, Notification.CategoryCall, StringComparison.OrdinalIgnoreCase))
            return true;

        var template = notification.Extras?.GetString(Notification.ExtraTemplate);
        if (!string.IsNullOrEmpty(template) &&
            template.Contains("CallStyle", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        bool isOngoing = (notification.Flags & NotificationFlags.OngoingEvent) != 0;
        if (isOngoing && CallChannelCatalog.IsKnownCallApp(packageName, defaultDialer))
        {
            var combined = $"{title} {body}";
            if (ContainsAnyHint(combined, IncomingCallHints) || ContainsAnyHint(combined, ActiveCallHints))
                return true;

            if (CallChannelCatalog.IsDialerPackage(packageName, defaultDialer))
                return true;
        }

        return false;
    }

    private static bool IsActiveConversation(Notification notification, string body)
    {
        var extras = notification.Extras;
        if (extras is not null && extras.GetBoolean(Notification.ExtraShowChronometer, false))
            return true;

        return ContainsAnyHint(body, ActiveCallHints);
    }

    private static bool IsMissedCall(string title, string body) =>
        ContainsAnyHint($"{title} {body}", MissedCallHints);

    private static bool ContainsAnyHint(string text, string[] hints)
    {
        foreach (var h in hints)
        {
            if (text.Contains(h, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool ShouldAutoStopForKey(string notifKey)
    {
        lock (CallSirenLock)
        {
            return _activeCallAutoStop &&
                   !string.IsNullOrEmpty(_activeCallSirenKey) &&
                   string.Equals(_activeCallSirenKey, notifKey, StringComparison.Ordinal) &&
                   SirenForegroundService.IsRunning &&
                   SirenForegroundService.ActivePayload?.Source == AlarmSource.IncomingCall;
        }
    }

    private static void TrackCallSiren(string notifKey, bool autoStop)
    {
        lock (CallSirenLock)
        {
            _activeCallSirenKey = notifKey;
            _activeCallAutoStop = autoStop;
        }
    }

    private static void ClearTrackedCallSiren()
    {
        lock (CallSirenLock)
        {
            _activeCallSirenKey = null;
            _activeCallAutoStop = false;
        }
    }

    private static string ComputeHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }

    private async Task EvaluateCallAndTriggerAsync(
        string notifKey,
        string packageName,
        CallChannelKind channelKind,
        string title,
        string body,
        DateTime utcNow)
    {
        try
        {
            var repository = IPlatformApplication.Current?.Services.GetService<IRuleRepository>()
                             ?? _fallbackRepository;

            var allRules = await repository.GetAllAsync().ConfigureAwait(false);
            var callRules = allRules
                .Where(r => r.IsEnabled && r.SourceType == RuleSourceType.IncomingCall)
                .ToList();

            if (callRules.Count == 0)
                return;

            var localNow = DateTime.Now;

            foreach (var rule in callRules)
            {
                if (!RuleMatcher.IsCallMatch(rule, channelKind, title, body, localNow, utcNow))
                    continue;

                System.Diagnostics.Debug.WriteLine($"[WakeAlert Call] MATCH rule #{rule.Id} ({rule.Name}) -> starting siren");

                await repository.MarkTriggeredAsync(rule.Id, utcNow).ConfigureAwait(false);
                TrackCallSiren(notifKey, autoStop: true);

                var payload = new AlarmPayload
                {
                    Title = string.IsNullOrWhiteSpace(title) ? rule.Name : title,
                    Message = string.IsNullOrWhiteSpace(body) ? $"{channelKind} Call" : body,
                    Source = AlarmSource.IncomingCall,
                    PackageName = packageName,
                    SoundId = rule.SoundId
                };

                SirenForegroundService.StartSiren(this, payload);
                break;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WakeAlert Call Listener ERROR] {ex}");
        }
    }

    private async Task EvaluateNotificationAndTriggerAsync(string packageName, string title, string body, DateTime utcNow)
    {
        try
        {
            var repository = IPlatformApplication.Current?.Services.GetService<IRuleRepository>()
                             ?? _fallbackRepository;

            var rules = await repository.GetActiveNotificationRulesAsync().ConfigureAwait(false);
            if (rules.Count == 0)
                return;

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