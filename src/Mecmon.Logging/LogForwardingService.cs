using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using Mecmon.Core;

namespace Mecmon.Logging;

public sealed record LogEntry(
    DateTimeOffset Timestamp,
    string Kind,
    string Severity,
    string Module,
    string Message);

public sealed class LogForwardingService
{
    private readonly Action<string>? _logInfo;
    private readonly Action<string>? _logWarning;
    private readonly Channel<QueuedEntry> _queue = Channel.CreateUnbounded<QueuedEntry>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

    private LogConfig _config;

    public LogForwardingService(
        LogConfig config,
        Action<string>? logInfo = null,
        Action<string>? logWarning = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _logInfo = logInfo;
        _logWarning = logWarning;
    }

    public LogConfig CurrentConfig => Volatile.Read(ref _config);

    public void Configure(LogConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Volatile.Write(ref _config, config);
    }

    public void Enqueue(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var config = Volatile.Read(ref _config);
        if (!HasEnabledForwarder(config))
        {
            return;
        }

        if (!_queue.Writer.TryWrite(new QueuedEntry(config, entry)))
        {
            _logWarning?.Invoke("log forwarding queue is closed; entry dropped.");
        }
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await DispatchAsync(item, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task DispatchAsync(QueuedEntry item, CancellationToken ct)
    {
        var config = item.Config;
        if (config.Syslog is { Enabled: true } syslog)
        {
            await TrySendAsync(
                "syslog",
                () => SyslogForwarder.SendAsync(syslog, item.Entry, ct),
                ct).ConfigureAwait(false);
        }

        if (config.WindowsEventLog is { Enabled: true } eventLog)
        {
            await TrySendAsync(
                "windowsEventLog",
                () => WindowsEventLogForwarder.SendAsync(eventLog, item.Entry, ct),
                ct).ConfigureAwait(false);
        }

        if (config.OpenTelemetry is { Enabled: true } openTelemetry)
        {
            await TrySendAsync(
                "openTelemetry",
                () => OpenTelemetryForwarder.SendAsync(openTelemetry, item.Entry, ct),
                ct).ConfigureAwait(false);
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A log forwarder failure is logged so other forwarders and the daemon keep running.")]
    private async Task TrySendAsync(string channel, Func<Task> send, CancellationToken ct)
    {
        try
        {
            await send().ConfigureAwait(false);
            _logInfo?.Invoke(FormattableString.Invariant($"log forwarded via {channel}."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logWarning?.Invoke(FormattableString.Invariant($"{channel} log forwarding failed: {ex.Message}"));
        }
    }

    private static bool HasEnabledForwarder(LogConfig config)
    {
        return config.Syslog is { Enabled: true } ||
            config.WindowsEventLog is { Enabled: true } ||
            config.OpenTelemetry is { Enabled: true };
    }

    private sealed record QueuedEntry(LogConfig Config, LogEntry Entry);
}
