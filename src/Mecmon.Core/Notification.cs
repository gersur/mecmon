namespace Mecmon.Core;

public enum UserNotificationSeverity
{
    Info,
    Warning,
    Critical,
}

public sealed record UserNotification(
    DateTimeOffset Timestamp,
    string EventKind,
    string Title,
    string Message,
    UserNotificationSeverity Severity);

public interface IUserNotifier
{
    ValueTask NotifyAsync(UserNotification notification, CancellationToken ct = default);
}
