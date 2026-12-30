using System.Globalization;
using System.Text.Json.Serialization;
using Mecmon.Core;

namespace Mecmon.Notify;

public sealed record WebhookPayload(
    DateTimeOffset Timestamp,
    string Event,
    string Title,
    string Message,
    string Host,
    string? Detail,
    double? DurationSeconds,
    string[]? StatusTokens,
    double? InputVoltage,
    double? OutputVoltage,
    double? LoadPercent,
    double? BatteryVoltage);

public sealed record NotificationContent(
    DateTimeOffset Timestamp,
    string EventKind,
    string Title,
    string Message,
    string Subject,
    string TextBody,
    UserNotificationSeverity Severity,
    WebhookPayload WebhookPayload)
{
    public UserNotification ToUserNotification()
    {
        return new UserNotification(Timestamp, EventKind, Title, Message, Severity);
    }
}

public sealed record NotificationChannelResult(string Channel, bool Success, string? Error);

public sealed record NotificationSendResult(bool Success, string? Error, NotificationChannelResult[] Results);

public static class NotificationFormatter
{
    public static NotificationContent ForPolicyEvent(
        PolicyEvent policyEvent,
        UpsSnapshot? snapshot,
        string hostName)
    {
        ArgumentNullException.ThrowIfNull(policyEvent);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostName);

        var eventKind = policyEvent.Kind.WireName();
        var label = EventLabel(policyEvent.Kind);
        var severity = EventSeverity(policyEvent.Kind);
        var lines = BuildEventLines(policyEvent, snapshot);
        var message = lines.Count == 0 ? label : string.Join(' ', lines);
        var title = FormattableString.Invariant($"mecmon: {label}");
        var subject = FormattableString.Invariant($"[mecmon] {label} on {hostName}");
        var textBody = BuildEmailBody(
            hostName,
            policyEvent.Timestamp,
            label,
            eventKind,
            lines);

        var webhook = new WebhookPayload(
            policyEvent.Timestamp,
            eventKind,
            title,
            message,
            hostName,
            policyEvent.Detail,
            policyEvent.Duration?.TotalSeconds,
            snapshot is null ? null : [.. snapshot.StatusTokens],
            snapshot?.InputVoltage,
            snapshot?.OutputVoltage,
            snapshot?.LoadPercent,
            snapshot?.BatteryVoltage);

        return new NotificationContent(
            policyEvent.Timestamp,
            eventKind,
            title,
            message,
            subject,
            textBody,
            severity,
            webhook);
    }

    public static NotificationContent ForTest(DateTimeOffset timestamp, string hostName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostName);

        const string label = "Test notification";
        const string eventKind = "test";
        const string message = "This is a test notification from mecmon.";
        var title = FormattableString.Invariant($"mecmon: {label}");
        var subject = FormattableString.Invariant($"[mecmon] {label} on {hostName}");
        var textBody = BuildEmailBody(
            hostName,
            timestamp,
            label,
            eventKind,
            [message]);
        var webhook = new WebhookPayload(
            timestamp,
            eventKind,
            title,
            message,
            hostName,
            null,
            null,
            null,
            null,
            null,
            null,
            null);

        return new NotificationContent(
            timestamp,
            eventKind,
            title,
            message,
            subject,
            textBody,
            UserNotificationSeverity.Info,
            webhook);
    }

    private static List<string> BuildEventLines(PolicyEvent policyEvent, UpsSnapshot? snapshot)
    {
        var lines = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(policyEvent.Detail))
        {
            lines.Add(FormattableString.Invariant($"Detail: {policyEvent.Detail}"));
        }

        if (policyEvent.Duration is { } duration)
        {
            lines.Add(FormattableString.Invariant($"Duration: {duration.TotalSeconds:0.###} s"));
        }

        if (snapshot is not null)
        {
            lines.Add(FormattableString.Invariant(
                $"UPS: {string.Join(' ', snapshot.StatusTokens)}; input={FormatNumber(snapshot.InputVoltage)} V, output={FormatNumber(snapshot.OutputVoltage)} V, load={FormatNumber(snapshot.LoadPercent)} %, battery={FormatNumber(snapshot.BatteryVoltage)} V, temp={FormatNumber(snapshot.TemperatureC)} C"));
        }

        return lines;
    }

    private static string BuildEmailBody(
        string hostName,
        DateTimeOffset timestamp,
        string label,
        string eventKind,
        List<string> lines)
    {
        var body = new List<string>
        {
            "mecmon notification",
            FormattableString.Invariant($"Event: {label} ({eventKind})"),
            FormattableString.Invariant($"Host: {hostName}"),
            FormattableString.Invariant($"Time: {timestamp.ToString("O", CultureInfo.InvariantCulture)}"),
        };

        for (var i = 0; i < lines.Count; i++)
        {
            body.Add(lines[i]);
        }

        return string.Join(Environment.NewLine, body);
    }

    private static string FormatNumber(double? value)
    {
        return value?.ToString("0.0", CultureInfo.InvariantCulture) ?? "n/a";
    }

    private static string EventLabel(PolicyEventKind kind) => kind switch
    {
        PolicyEventKind.PowerLost => "Mains power lost",
        PolicyEventKind.PowerRestored => "Mains power restored",
        PolicyEventKind.BatteryLow => "Battery low",
        PolicyEventKind.ShutdownScheduled => "Shutdown scheduled",
        PolicyEventKind.ShutdownCancelled => "Shutdown cancelled",
        PolicyEventKind.ShutdownStarted => "Shutdown started",
        PolicyEventKind.UpsFault => "UPS fault",
        PolicyEventKind.SelfTestStarted => "Battery self-test started",
        PolicyEventKind.SelfTestFinished => "Battery self-test finished",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown policy event kind."),
    };

    private static UserNotificationSeverity EventSeverity(PolicyEventKind kind) => kind switch
    {
        PolicyEventKind.BatteryLow => UserNotificationSeverity.Critical,
        PolicyEventKind.ShutdownScheduled => UserNotificationSeverity.Critical,
        PolicyEventKind.ShutdownStarted => UserNotificationSeverity.Critical,
        PolicyEventKind.UpsFault => UserNotificationSeverity.Critical,
        PolicyEventKind.PowerLost => UserNotificationSeverity.Warning,
        _ => UserNotificationSeverity.Info,
    };
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WebhookPayload))]
internal sealed partial class NotificationJsonContext : JsonSerializerContext
{
}
