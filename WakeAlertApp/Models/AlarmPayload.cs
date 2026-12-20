namespace WakeAlertApp.Models;

public enum AlarmSource
{
    Test,
    NotificationListener,
    CloudCryptoPush,
    IncomingCall
}

public sealed class AlarmPayload
{
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public AlarmSource Source { get; init; } = AlarmSource.Test;
    public string? PackageName { get; init; }
    public string? SoundId { get; init; }
    public DateTimeOffset TriggeredAt { get; init; } = DateTimeOffset.UtcNow;
}