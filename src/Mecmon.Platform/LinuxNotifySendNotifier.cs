using System.ComponentModel;
using System.Diagnostics;
using Mecmon.Core;

namespace Mecmon.Platform;

public sealed class LinuxNotifySendNotifier : IUserNotifier
{
    public ValueTask NotifyAsync(UserNotification notification, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("notify-send is only available on Linux desktop sessions.");
        }

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
        {
            return ValueTask.CompletedTask;
        }

        var urgency = notification.Severity switch
        {
            UserNotificationSeverity.Critical => "critical",
            UserNotificationSeverity.Warning => "normal",
            _ => "low",
        };
        var startInfo = new ProcessStartInfo
        {
            FileName = "notify-send",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("--app-name=mecmon");
        startInfo.ArgumentList.Add("--urgency");
        startInfo.ArgumentList.Add(urgency);
        startInfo.ArgumentList.Add(notification.Title);
        startInfo.ArgumentList.Add(notification.Message);
        try
        {
            using var process = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
        }

        return ValueTask.CompletedTask;
    }
}
