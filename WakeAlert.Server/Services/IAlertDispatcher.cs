using WakeAlert.Server.Models;

namespace WakeAlert.Server.Services;

public interface IAlertDispatcher
{
    Task DispatchAsync(CloudAlertRule rule, string title, string message, CancellationToken ct);
}

public sealed class ConsoleAndDbAlertDispatcher(
    ServerDatabase database,
    ILogger<ConsoleAndDbAlertDispatcher> logger) : IAlertDispatcher
{
    public async Task DispatchAsync(CloudAlertRule rule, string title, string message, CancellationToken ct)
    {
        var device = await database.GetDeviceAsync(rule.DeviceId);

        await database.SaveFiredEventAsync(new FiredAlertEvent
        {
            DeviceId = rule.DeviceId,
            RuleId = rule.Id,
            Title = title,
            Message = message,
            TriggeredAtUtc = DateTime.UtcNow
        });

        var tokenPreview = string.IsNullOrWhiteSpace(device?.FcmToken)
            ? "NO_FCM_TOKEN"
            : device.FcmToken[..Math.Min(12, device.FcmToken.Length)] + "...";

        logger.LogWarning(
            "🚨 ALARM FIRED | Device={DeviceId} ({Token}) | Rule=#{RuleId} | {Title} — {Message}",
            rule.DeviceId, tokenPreview, rule.Id, title, message);
    }
}