using Mecmon.Core;
using Mecmon.Notify;

namespace Mecmon.Notify.Tests;

public sealed class NotificationFormatterTests
{
    [Fact]
    public void Policy_event_builds_model_neutral_content()
    {
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var policyEvent = new PolicyEvent(
            PolicyEventKind.PowerLost,
            timestamp,
            "mains",
            TimeSpan.FromSeconds(12.5));
        var snapshot = new UpsSnapshot(
            timestamp,
            0.0,
            0.0,
            237.0,
            37,
            50.0,
            13.4,
            29.0,
            null,
            null,
            UpsFlags.OnBattery,
            new HashSet<string>(StringComparer.Ordinal) { "OB" });

        var content = NotificationFormatter.ForPolicyEvent(policyEvent, snapshot, "host-1");

        Assert.Equal("power_lost", content.EventKind);
        Assert.Equal(UserNotificationSeverity.Warning, content.Severity);
        Assert.Equal("mecmon: Mains power lost", content.Title);
        Assert.Contains("Detail: mains", content.Message, StringComparison.Ordinal);
        Assert.Contains("Duration: 12.5 s", content.Message, StringComparison.Ordinal);
        Assert.Contains("UPS: OB", content.Message, StringComparison.Ordinal);
        Assert.Contains("input=0.0 V", content.Message, StringComparison.Ordinal);
        Assert.Equal("[mecmon] Mains power lost on host-1", content.Subject);
        Assert.Contains("Event: Mains power lost (power_lost)", content.TextBody, StringComparison.Ordinal);
        Assert.Contains("Host: host-1", content.TextBody, StringComparison.Ordinal);
        Assert.Contains("Time: 2026-01-02T03:04:05.0000000+00:00", content.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("this unit", content.TextBody, StringComparison.OrdinalIgnoreCase);

        var webhook = content.WebhookPayload;
        Assert.Equal("power_lost", webhook.Event);
        Assert.Equal("host-1", webhook.Host);
        Assert.Equal("mains", webhook.Detail);
        Assert.Equal(12.5, webhook.DurationSeconds!.Value);
        Assert.NotNull(webhook.StatusTokens);
        Assert.Equal(["OB"], webhook.StatusTokens);
        Assert.Equal(0.0, webhook.InputVoltage!.Value);
        Assert.Equal(237.0, webhook.OutputVoltage!.Value);
        Assert.Equal(37.0, webhook.LoadPercent!.Value);
        Assert.Equal(13.4, webhook.BatteryVoltage!.Value);
    }

    [Fact]
    public void Battery_low_and_shutdown_events_are_critical()
    {
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        var batteryLow = NotificationFormatter.ForPolicyEvent(
            new PolicyEvent(PolicyEventKind.BatteryLow, timestamp),
            null,
            "host-1");
        var shutdown = NotificationFormatter.ForPolicyEvent(
            new PolicyEvent(PolicyEventKind.ShutdownStarted, timestamp, "manual"),
            null,
            "host-1");

        Assert.Equal(UserNotificationSeverity.Critical, batteryLow.Severity);
        Assert.Equal("mecmon: Battery low", batteryLow.Title);
        Assert.Equal(UserNotificationSeverity.Critical, shutdown.Severity);
        Assert.Equal("mecmon: Shutdown started", shutdown.Title);
        Assert.Contains("Detail: manual", shutdown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Test_notification_content_is_complete()
    {
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        var content = NotificationFormatter.ForTest(timestamp, "host-1");

        Assert.Equal("test", content.EventKind);
        Assert.Equal("mecmon: Test notification", content.Title);
        Assert.Equal("This is a test notification from mecmon.", content.Message);
        Assert.Equal("[mecmon] Test notification on host-1", content.Subject);
        Assert.Contains("Host: host-1", content.TextBody, StringComparison.Ordinal);
        Assert.Contains("This is a test notification from mecmon.", content.TextBody, StringComparison.Ordinal);
        Assert.Equal("test", content.WebhookPayload.Event);
        Assert.Equal(timestamp, content.WebhookPayload.Timestamp);
    }
}
