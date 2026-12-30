using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Mecmon.Core;

namespace Mecmon.Logging;

public static class SyslogForwarder
{
    public static async Task SendAsync(SyslogConfig config, LogEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(entry);

        var frame = FormatFrame(config, entry);
        var bytes = Encoding.UTF8.GetBytes(frame);
        if (config.Protocol == SyslogProtocol.Tcp)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(config.Host, config.Port, ct).ConfigureAwait(false);
            await using var stream = client.GetStream();
            var header = Encoding.ASCII.GetBytes(FormattableString.Invariant($"{bytes.Length} "));
            await stream.WriteAsync(header, ct).ConfigureAwait(false);
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            return;
        }

        using var udp = new UdpClient();
        _ = await udp.SendAsync(bytes.AsMemory(), config.Host, config.Port, ct).ConfigureAwait(false);
    }

    public static string FormatFrame(SyslogConfig config, LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(entry);

        const int facility = 16;
        var severity = entry.Severity switch
        {
            "Critical" => 2,
            "Warning" => 4,
            _ => 6,
        };
        var priority = (facility * 8) + severity;
        var timestamp = entry.Timestamp.UtcDateTime.ToString(
            "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
            CultureInfo.InvariantCulture);
        var host = string.IsNullOrWhiteSpace(Environment.MachineName) ? "localhost" : Environment.MachineName;
        var messageId = SanitizeMessageId(entry.Kind);
        var message = entry.Message
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
        return FormattableString.Invariant(
            $"<{priority}>1 {timestamp} {host} mecmon - {messageId} - {message}");
    }

    private static string SanitizeMessageId(string value)
    {
        var builder = new StringBuilder(Math.Min(value.Length, 32));
        for (var i = 0; i < value.Length && builder.Length < 32; i++)
        {
            var c = value[i];
            if (c is > ' ' and <= '~')
            {
                builder.Append(c);
            }
        }

        return builder.Length == 0 ? "-" : builder.ToString();
    }
}
