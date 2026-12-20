using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using WakeAlert.Server.Models;

namespace WakeAlert.Server.Services;

public interface IAlertDispatcher
{
    Task DispatchAsync(CloudAlertRule rule, string title, string message, CancellationToken ct);
    Task<(bool Sent, string Info)> SendTestPushAsync(string deviceId, string title, string message, CancellationToken ct);
}

public sealed class FcmAlertDispatcher(
    ServerDatabase database,
    ILogger<FcmAlertDispatcher> logger) : IAlertDispatcher
{
    public async Task DispatchAsync(CloudAlertRule rule, string title, string message, CancellationToken ct)
    {
        await database.SaveFiredEventAsync(new FiredAlertEvent
        {
            DeviceId = rule.DeviceId,
            RuleId = rule.Id,
            Title = title,
            Message = message,
            TriggeredAtUtc = DateTime.UtcNow
        });

        var (sent, info) = await SendDataPushCoreAsync(
            rule.DeviceId,
            title,
            message,
            rule.Id,
            rule.Symbol,
            ct);

        logger.LogWarning(
            "ALARM FIRED | Device={DeviceId} | Rule=#{RuleId} | FCM={Sent} ({Info}) | {Title} - {Message}",
            rule.DeviceId, rule.Id, sent, info, title, message);
    }

    public Task<(bool Sent, string Info)> SendTestPushAsync(
        string deviceId,
        string title,
        string message,
        CancellationToken ct) =>
        SendDataPushCoreAsync(deviceId, title, message, ruleId: 0, symbol: "TEST", ct);

    private async Task<(bool Sent, string Info)> SendDataPushCoreAsync(
        string deviceId,
        string title,
        string message,
        int ruleId,
        string? symbol,
        CancellationToken ct)
    {
        if (FirebaseApp.DefaultInstance is null)
            return (false, "FirebaseApp not initialized (check firebase-adminsdk.json)");

        var device = await database.GetDeviceAsync(deviceId);
        if (device is null)
            return (false, "Device not found in DB");

        if (string.IsNullOrWhiteSpace(device.FcmToken) ||
            device.FcmToken.StartsWith("pending-", StringComparison.OrdinalIgnoreCase) ||
            device.FcmToken.StartsWith("local-", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Device has no real FCM token yet");
        }

        // Data-only + Priority.High будит Android из режима Doze и передаёт управление в WakeFirebaseMessagingService
        var fcmMessage = new Message
        {
            Token = device.FcmToken,
            Android = new AndroidConfig
            {
                Priority = Priority.High,
                TimeToLive = TimeSpan.FromMinutes(5)
            },
            Data = new Dictionary<string, string>
            {
                ["type"] = "alarm",
                ["title"] = title,
                ["message"] = message,
                ["ruleId"] = ruleId.ToString(),
                ["symbol"] = symbol ?? string.Empty
            }
        };

        try
        {
            var messageId = await FirebaseMessaging.DefaultInstance.SendAsync(fcmMessage, ct);
            return (true, $"id={messageId}");
        }
        catch (FirebaseMessagingException ex)
        {
            logger.LogError(ex, "FCM send failed for device {DeviceId} (code={Code})", deviceId, ex.MessagingErrorCode);
            return (false, $"FCM error: {ex.MessagingErrorCode} - {ex.Message}");
        }
    }
}