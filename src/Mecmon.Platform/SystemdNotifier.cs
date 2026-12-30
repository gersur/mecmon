using System.Net.Sockets;
using System.Text;
using Mecmon.Core;

namespace Mecmon.Platform;

public sealed class SystemdNotifier : ISystemdNotifier
{
    private readonly string? _socketPath;

    public SystemdNotifier(string? socketPath = null)
    {
        _socketPath = socketPath ?? Environment.GetEnvironmentVariable("NOTIFY_SOCKET");
    }

    public ValueTask NotifyReadyAsync(CancellationToken ct = default)
    {
        return NotifyAsync("READY=1", ct);
    }

    public ValueTask NotifyStoppingAsync(CancellationToken ct = default)
    {
        return NotifyAsync("STOPPING=1", ct);
    }

    public async ValueTask NotifyAsync(string message, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(message);
        if (string.IsNullOrEmpty(_socketPath))
        {
            return;
        }

        var path = _socketPath;
        if (path[0] == '@')
        {
            path = "\0" + path[1..];
        }

        using var socket = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
        await socket.SendToAsync(
            Encoding.UTF8.GetBytes(message),
            SocketFlags.None,
            new UnixDomainSocketEndPoint(path),
            ct).ConfigureAwait(false);
    }
}
