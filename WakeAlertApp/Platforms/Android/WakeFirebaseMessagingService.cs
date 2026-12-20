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

        data.TryGetValue("title", out var title);
        data.TryGetValue("message", out var body);
        data.TryGetValue("soundId", out var soundId);

        System.Diagnostics.Debug.WriteLine($"[WakeAlert FCM] Push received -> {title} | {body}");

        var payload = new AlarmPayload
        {
            Title = string.IsNullOrWhiteSpace(title) ? LocalizationManager.Instance["AppTitle"] : title,
            Message = body ?? string.Empty,
            Source = AlarmSource.CloudCryptoPush,
            SoundId = string.IsNullOrWhiteSpace(soundId) ? null : soundId
        };

        SirenForegroundService.StartSiren(this, payload);
    }
}