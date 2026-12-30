using Mecmon.Core;

namespace Mecmon.Notify;

public sealed class LoggingUserNotifier : IUserNotifier
{
    private readonly Action<string> _log;

    public LoggingUserNotifier(Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
    }

    public ValueTask NotifyAsync(UserNotification notification, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        _log(FormattableString.Invariant(
            $"desktop notification [{notification.EventKind}]: {notification.Title}: {notification.Message}"));
        return ValueTask.CompletedTask;
    }
}
