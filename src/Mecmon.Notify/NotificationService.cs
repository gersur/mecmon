using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using Mecmon.Core;

namespace Mecmon.Notify;

public sealed class NotificationService
{
    private readonly IUserNotifier _desktop;
    private readonly Action<string>? _logInfo;
    private readonly Action<string>? _logWarning;
    private readonly TimeProvider _timeProvider;
    private readonly string _hostName;
    private readonly Channel<QueuedNotification> _queue = Channel.CreateUnbounded<QueuedNotification>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

    private NotifyConfig _config;

    public NotificationService(
        NotifyConfig config,
        IUserNotifier userNotifier,
        Action<string>? logInfo = null,
        Action<string>? logWarning = null,
        TimeProvider? timeProvider = null,
        string? hostName = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(userNotifier);
        _config = config;
        _desktop = userNotifier;
        _logInfo = logInfo;
        _logWarning = logWarning;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _hostName = string.IsNullOrWhiteSpace(hostName) ? Environment.MachineName : hostName;
    }

    public NotifyConfig CurrentConfig => Volatile.Read(ref _config);

    public void Configure(NotifyConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Volatile.Write(ref _config, config);
    }

    public void Enqueue(PolicyEvent policyEvent, UpsSnapshot? snapshot = null)
    {
        ArgumentNullException.ThrowIfNull(policyEvent);
        var config = Volatile.Read(ref _config);
        var eventKind = policyEvent.Kind.WireName();
        if (!ShouldNotify(config, eventKind) || !HasAnyChannel(config))
        {
            return;
        }

        var content = NotificationFormatter.ForPolicyEvent(policyEvent, snapshot, _hostName);
        if (!_queue.Writer.TryWrite(new QueuedNotification(config, content)))
        {
            _logWarning?.Invoke(FormattableString.Invariant(
                $"notification queue is closed; dropped {eventKind}."));
        }
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await DispatchQueuedAsync(item, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    public async Task<NotificationSendResult> SendTestAsync(string? channel, CancellationToken ct = default)
    {
        if (!TryNormalizeChannel(channel, out var selected, out var channelError))
        {
            return new NotificationSendResult(false, channelError, []);
        }

        var config = Volatile.Read(ref _config);
        var content = NotificationFormatter.ForTest(_timeProvider.GetUtcNow(), _hostName);
        var results = new List<NotificationChannelResult>(3);

        if (selected == "all")
        {
            if (config.Desktop)
            {
                results.Add(await SendViaChannelAsync("desktop", content, config, ct).ConfigureAwait(false));
            }

            if (config.Smtp is not null)
            {
                results.Add(await SendViaChannelAsync("smtp", content, config, ct).ConfigureAwait(false));
            }

            if (!string.IsNullOrWhiteSpace(config.Webhook))
            {
                results.Add(await SendViaChannelAsync("webhook", content, config, ct).ConfigureAwait(false));
            }

            if (results.Count == 0)
            {
                return new NotificationSendResult(false, "No notification channels are configured.", []);
            }
        }
        else
        {
            results.Add(await SendViaChannelAsync(selected, content, config, ct).ConfigureAwait(false));
        }

        var success = true;
        for (var i = 0; i < results.Count; i++)
        {
            if (!results[i].Success)
            {
                success = false;
                break;
            }
        }

        return new NotificationSendResult(
            success,
            success ? null : "One or more notification channels failed.",
            [.. results]);
    }

    private async Task DispatchQueuedAsync(QueuedNotification item, CancellationToken ct)
    {
        var config = item.Config;
        if (config.Desktop)
        {
            await SendAndLogAsync("desktop", item.Content, config, ct).ConfigureAwait(false);
        }

        if (config.Smtp is not null)
        {
            await SendAndLogAsync("smtp", item.Content, config, ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(config.Webhook))
        {
            await SendAndLogAsync("webhook", item.Content, config, ct).ConfigureAwait(false);
        }
    }

    private async Task SendAndLogAsync(
        string channel,
        NotificationContent content,
        NotifyConfig config,
        CancellationToken ct)
    {
        var result = await SendViaChannelAsync(channel, content, config, ct).ConfigureAwait(false);
        if (result.Success)
        {
            _logInfo?.Invoke(FormattableString.Invariant(
                $"notification {content.EventKind} sent via {channel}."));
        }
    }

    private async Task<NotificationChannelResult> SendViaChannelAsync(
        string channel,
        NotificationContent content,
        NotifyConfig config,
        CancellationToken ct)
    {
        if (channel == "desktop")
        {
            if (!config.Desktop)
            {
                return new NotificationChannelResult("desktop", false, "Desktop notifications are disabled.");
            }

            return await SendSafeAsync(
                channel,
                () => _desktop.NotifyAsync(content.ToUserNotification(), ct),
                ct).ConfigureAwait(false);
        }

        if (channel == "smtp")
        {
            if (config.Smtp is not { } smtp)
            {
                return new NotificationChannelResult("smtp", false, "SMTP is not configured.");
            }

            return await SendSafeAsync(
                channel,
                () => new ValueTask(SmtpEmailSender.SendAsync(smtp, content, ct)),
                ct).ConfigureAwait(false);
        }

        if (channel == "webhook")
        {
            if (string.IsNullOrWhiteSpace(config.Webhook))
            {
                return new NotificationChannelResult("webhook", false, "Webhook is not configured.");
            }

            return await SendSafeAsync(
                channel,
                () => new ValueTask(WebhookNotificationSender.SendAsync(config.Webhook, content, ct)),
                ct).ConfigureAwait(false);
        }

        return new NotificationChannelResult(channel, false, "Unknown notification channel.");
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A notification channel failure is logged so other channels and the UPS loop continue.")]
    private async Task<NotificationChannelResult> SendSafeAsync(
        string channel,
        Func<ValueTask> send,
        CancellationToken ct)
    {
        try
        {
            await send().ConfigureAwait(false);
            return new NotificationChannelResult(channel, true, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logWarning?.Invoke(FormattableString.Invariant(
                $"{channel} notification failed: {ex.Message}"));
            return new NotificationChannelResult(channel, false, ex.Message);
        }
    }

    private static bool TryNormalizeChannel(string? channel, out string normalized, out string? error)
    {
        normalized = "all";
        error = null;
        if (string.IsNullOrWhiteSpace(channel))
        {
            return true;
        }

        var value = channel.Trim().ToLowerInvariant();
        if (value is "all" or "desktop" or "smtp" or "webhook")
        {
            normalized = value;
            return true;
        }

        error = FormattableString.Invariant($"Unknown notification channel '{channel}'.");
        return false;
    }

    private static bool ShouldNotify(NotifyConfig config, string eventKind)
    {
        if (config.Events.Length == 0)
        {
            return true;
        }

        for (var i = 0; i < config.Events.Length; i++)
        {
            if (string.Equals(config.Events[i], eventKind, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAnyChannel(NotifyConfig config)
    {
        return config.Desktop || config.Smtp is not null || !string.IsNullOrWhiteSpace(config.Webhook);
    }

    private sealed record QueuedNotification(NotifyConfig Config, NotificationContent Content);
}
