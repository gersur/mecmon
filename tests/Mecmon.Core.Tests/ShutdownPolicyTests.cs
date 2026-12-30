using Mecmon.Core;
using Microsoft.Extensions.Time.Testing;

namespace Mecmon.Core.Tests;

public sealed class ShutdownPolicyTests
{
    private static readonly DelayOption[] Delays =
    [
        new("30s", TimeSpan.FromSeconds(30)),
        new("47s", TimeSpan.FromSeconds(47)),
        new("60s", TimeSpan.FromMinutes(1)),
        new("2m", TimeSpan.FromMinutes(2)),
        new("3m", TimeSpan.FromMinutes(3)),
    ];

    [Fact]
    public void Defaults_match_locked_decisions()
    {
        var options = new ShutdownPolicyOptions();

        Assert.Equal(120, options.OnBatteryGraceSeconds);
        Assert.Equal(0, options.OnBatteryLowSeconds);
        Assert.False(options.DryRun);
        Assert.Equal(UpsOutputMode.StayOff, options.UpsOutput);
        Assert.Equal(3, options.UpsOutputDelayMinutes);
    }

    [Fact]
    public void Constructor_rejects_invalid_options()
    {
        var time = CreateTime();
        Assert.Throws<ArgumentNullException>(() => new ShutdownPolicy(null!, Delays, time));
        Assert.Throws<ArgumentNullException>(() => new ShutdownPolicy(new ShutdownPolicyOptions(), null!, time));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShutdownPolicy(
            new ShutdownPolicyOptions { OnBatteryGraceSeconds = -1 }, Delays, time));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShutdownPolicy(
            new ShutdownPolicyOptions { OnBatteryLowSeconds = -1 }, Delays, time));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShutdownPolicy(
            new ShutdownPolicyOptions { UpsOutputDelayMinutes = 0 }, Delays, time));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShutdownPolicy(
            new ShutdownPolicyOptions { UpsOutput = (UpsOutputMode)99 }, Delays, time));
        Assert.Throws<ArgumentException>(() => new ShutdownPolicy(
            new ShutdownPolicyOptions { UpsOutputDelayMinutes = 9 }, Delays, time));
    }

    [Fact]
    public void Mains_samples_emit_nothing_and_stay_on_mains()
    {
        var (policy, _) = Create();

        var first = policy.Observe(Snapshot(UpsFlags.None));
        var second = policy.Observe(Snapshot(UpsFlags.None));

        AssertSame(PolicyUpdate.Empty, first);
        AssertSame(PolicyUpdate.Empty, second);
        Assert.Equal(PolicyState.OnMains, policy.State);
        Assert.Null(policy.OutageStartedAt);
        Assert.Null(policy.ShutdownDeadline);
        Assert.Null(policy.ShutdownScheduledAt);
        Assert.False(policy.ShutdownCommitted);
    }

    [Fact]
    public void Power_loss_enters_on_battery_and_starts_grace_timer()
    {
        var (policy, time) = Create();
        time.Advance(TimeSpan.FromSeconds(10));

        var update = policy.Observe(Snapshot(UpsFlags.OnBattery));

        AssertKinds(update, PolicyEventKind.PowerLost);
        Assert.Empty(update.Actions);
        Assert.Equal(PolicyState.OnBattery, policy.State);
        Assert.Equal(time.GetUtcNow(), policy.OutageStartedAt);
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(120), policy.ShutdownDeadline);
        Assert.Equal(time.GetUtcNow(), policy.StateSince);
    }

    [Fact]
    public void Repeated_on_battery_samples_do_not_duplicate_events_or_restart_timer()
    {
        var (policy, time) = Create();
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        var deadline = policy.ShutdownDeadline;
        time.Advance(TimeSpan.FromSeconds(30));

        var update = policy.Observe(Snapshot(UpsFlags.OnBattery));

        AssertSame(PolicyUpdate.Empty, update);
        Assert.Equal(deadline, policy.ShutdownDeadline);
    }

    [Fact]
    public void Grace_expiry_schedules_shutdown_and_commit_emits_ordered_actions()
    {
        var (policy, time) = Create();
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(119));

        AssertSame(PolicyUpdate.Empty, policy.Tick());
        Assert.Equal(PolicyState.OnBattery, policy.State);

        time.Advance(TimeSpan.FromSeconds(1));
        var scheduled = policy.Tick();

        AssertKinds(scheduled, PolicyEventKind.ShutdownScheduled);
        Assert.Equal("on_battery_grace", scheduled.Events[0].Detail);
        Assert.Empty(scheduled.Actions);
        Assert.Equal(PolicyState.ShuttingDown, policy.State);
        Assert.Equal(time.GetUtcNow(), policy.ShutdownScheduledAt);
        Assert.Null(policy.ShutdownDeadline);
        Assert.False(policy.ShutdownCommitted);

        var commit = policy.CommitShutdown();

        AssertKinds(commit, PolicyEventKind.ShutdownStarted);
        Assert.Null(commit.Events[0].Detail);
        Assert.True(policy.ShutdownCommitted);
        Assert.Collection(
            commit.Actions,
            first =>
            {
                Assert.Equal(PolicyActionKind.UpsOutputOff, first.Kind);
                var command = Assert.IsType<UpsCommand>(first.Command);
                Assert.Equal(UpsCommandKind.OutputOff, command.Kind);
                Assert.Equal(new DelayOption("3m", TimeSpan.FromMinutes(3)), command.Delay);
            },
            second => Assert.Equal(PolicyActionKind.OsShutdown, second.Kind));

        AssertSame(PolicyUpdate.Empty, policy.CommitShutdown());
        AssertSame(PolicyUpdate.Empty, policy.Tick());
    }

    [Fact]
    public void Power_restore_during_grace_cancels_timer_and_records_outage_duration()
    {
        var (policy, time) = Create();
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(45));

        var update = policy.Observe(Snapshot(UpsFlags.None));

        AssertKinds(update, PolicyEventKind.PowerRestored);
        Assert.Equal(TimeSpan.FromSeconds(45), update.Events[0].Duration);
        Assert.Empty(update.Actions);
        Assert.Equal(PolicyState.OnMains, policy.State);
        Assert.Null(policy.OutageStartedAt);
        Assert.Null(policy.ShutdownDeadline);

        time.Advance(TimeSpan.FromSeconds(300));
        AssertSame(PolicyUpdate.Empty, policy.Tick());
        Assert.Equal(PolicyState.OnMains, policy.State);
    }

    [Fact]
    public void Power_restore_while_shutting_down_before_commit_cancels_shutdown()
    {
        var (policy, time) = Create();
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(120));
        _ = policy.Tick();
        Assert.Equal(PolicyState.ShuttingDown, policy.State);
        time.Advance(TimeSpan.FromSeconds(5));

        var update = policy.Observe(Snapshot(UpsFlags.None));

        AssertKinds(update, PolicyEventKind.PowerRestored, PolicyEventKind.ShutdownCancelled);
        Assert.Equal(TimeSpan.FromSeconds(125), update.Events[0].Duration);
        Assert.Equal(PolicyState.OnMains, policy.State);
        Assert.Null(policy.ShutdownScheduledAt);
        Assert.Null(policy.OutageStartedAt);
        Assert.False(policy.ShutdownCommitted);
        AssertSame(PolicyUpdate.Empty, policy.CommitShutdown());
    }

    [Fact]
    public void Power_restore_after_commit_does_not_cancel_shutdown()
    {
        var (policy, time) = Create();
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(120));
        _ = policy.Tick();
        _ = policy.CommitShutdown();
        time.Advance(TimeSpan.FromSeconds(10));

        var update = policy.Observe(Snapshot(UpsFlags.None));

        AssertKinds(update, PolicyEventKind.PowerRestored);
        Assert.Equal(PolicyState.ShuttingDown, policy.State);
        Assert.True(policy.ShutdownCommitted);
        AssertSame(PolicyUpdate.Empty, policy.CommitShutdown());
    }

    [Fact]
    public void Zero_grace_schedules_shutdown_on_first_power_loss_sample()
    {
        var (policy, _) = Create(new ShutdownPolicyOptions { OnBatteryGraceSeconds = 0 });

        var update = policy.Observe(Snapshot(UpsFlags.OnBattery));

        AssertKinds(update, PolicyEventKind.PowerLost, PolicyEventKind.ShutdownScheduled);
        Assert.Equal("on_battery_grace", update.Events[1].Detail);
        Assert.Equal(PolicyState.ShuttingDown, policy.State);
    }

    [Fact]
    public void Battery_low_with_zero_delay_schedules_shutdown_immediately()
    {
        var (policy, time) = Create();
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(5));

        var update = policy.Observe(Snapshot(UpsFlags.OnBattery | UpsFlags.BatteryLow));

        AssertKinds(update, PolicyEventKind.BatteryLow, PolicyEventKind.ShutdownScheduled);
        Assert.Equal("battery_low", update.Events[1].Detail);
        Assert.Equal(PolicyState.ShuttingDown, policy.State);
    }

    [Fact]
    public void Battery_low_with_timer_moves_deadline_earlier()
    {
        var (policy, time) = Create(new ShutdownPolicyOptions
        {
            OnBatteryGraceSeconds = 120,
            OnBatteryLowSeconds = 30,
        });
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(10));

        var low = policy.Observe(Snapshot(UpsFlags.OnBattery | UpsFlags.BatteryLow));

        AssertKinds(low, PolicyEventKind.BatteryLow);
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(30), policy.ShutdownDeadline);
        time.Advance(TimeSpan.FromSeconds(29));
        AssertSame(PolicyUpdate.Empty, policy.Tick());
        time.Advance(TimeSpan.FromSeconds(1));

        var scheduled = policy.Tick();

        AssertKinds(scheduled, PolicyEventKind.ShutdownScheduled);
        Assert.Equal("battery_low", scheduled.Events[0].Detail);
    }

    [Fact]
    public void Battery_low_timer_longer_than_grace_keeps_grace_deadline()
    {
        var (policy, time) = Create(new ShutdownPolicyOptions
        {
            OnBatteryGraceSeconds = 30,
            OnBatteryLowSeconds = 60,
        });
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(10));

        var low = policy.Observe(Snapshot(UpsFlags.OnBattery | UpsFlags.BatteryLow));

        AssertKinds(low, PolicyEventKind.BatteryLow);
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(20), policy.ShutdownDeadline);
        time.Advance(TimeSpan.FromSeconds(20));

        var scheduled = policy.Tick();

        AssertKinds(scheduled, PolicyEventKind.ShutdownScheduled);
        Assert.Equal("on_battery_grace", scheduled.Events[0].Detail);
    }

    [Fact]
    public void Battery_low_event_is_emitted_once_while_flag_stays_set()
    {
        var (policy, time) = Create(new ShutdownPolicyOptions { OnBatteryLowSeconds = 30 });
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        var low = Snapshot(UpsFlags.OnBattery | UpsFlags.BatteryLow);

        var first = policy.Observe(low);
        var deadline = policy.ShutdownDeadline;
        time.Advance(TimeSpan.FromSeconds(5));
        var second = policy.Observe(low);

        AssertKinds(first, PolicyEventKind.BatteryLow);
        AssertSame(PolicyUpdate.Empty, second);
        Assert.Equal(deadline, policy.ShutdownDeadline);
    }

    [Fact]
    public void Self_test_suppresses_power_loss_and_battery_low()
    {
        var (policy, time) = Create();
        var test = Snapshot(UpsFlags.OnBattery | UpsFlags.SelfTest | UpsFlags.BatteryLow);

        var started = policy.Observe(test);

        AssertKinds(started, PolicyEventKind.SelfTestStarted);
        Assert.Equal(PolicyState.OnMains, policy.State);
        Assert.Null(policy.OutageStartedAt);
        time.Advance(TimeSpan.FromSeconds(500));
        AssertSame(PolicyUpdate.Empty, policy.Tick());
        AssertSame(PolicyUpdate.Empty, policy.Observe(test));

        var finished = policy.Observe(Snapshot(UpsFlags.None));

        AssertKinds(finished, PolicyEventKind.SelfTestFinished);
        Assert.Equal(PolicyState.OnMains, policy.State);
    }

    [Fact]
    public void Self_test_while_on_battery_keeps_state_and_deadline()
    {
        var (policy, time) = Create(new ShutdownPolicyOptions { OnBatteryGraceSeconds = 60 });
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        var deadline = policy.ShutdownDeadline;
        time.Advance(TimeSpan.FromSeconds(10));

        var started = policy.Observe(Snapshot(UpsFlags.OnBattery | UpsFlags.SelfTest));

        AssertKinds(started, PolicyEventKind.SelfTestStarted);
        Assert.Equal(PolicyState.OnBattery, policy.State);
        Assert.Equal(deadline, policy.ShutdownDeadline);

        var finished = policy.Observe(Snapshot(UpsFlags.OnBattery));

        AssertKinds(finished, PolicyEventKind.SelfTestFinished);
        Assert.Equal(PolicyState.OnBattery, policy.State);
        time.Advance(TimeSpan.FromSeconds(50));

        var scheduled = policy.Tick();

        AssertKinds(scheduled, PolicyEventKind.ShutdownScheduled);
    }

    [Fact]
    public void Fault_rising_edge_emits_once_and_reemits_after_clear()
    {
        var (policy, _) = Create();
        var fault = Snapshot(UpsFlags.Fault);

        var first = policy.Observe(fault);
        var second = policy.Observe(fault);
        var clear = policy.Observe(Snapshot(UpsFlags.None));
        var again = policy.Observe(fault);

        AssertKinds(first, PolicyEventKind.UpsFault);
        AssertSame(PolicyUpdate.Empty, second);
        AssertSame(PolicyUpdate.Empty, clear);
        AssertKinds(again, PolicyEventKind.UpsFault);
    }

    [Fact]
    public void Dry_run_commits_without_emitting_actions()
    {
        var (policy, time) = Create(new ShutdownPolicyOptions { DryRun = true });
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(120));
        _ = policy.Tick();

        var commit = policy.CommitShutdown();

        AssertKinds(commit, PolicyEventKind.ShutdownStarted);
        Assert.Equal("dry-run", commit.Events[0].Detail);
        Assert.Empty(commit.Actions);
        Assert.True(policy.ShutdownCommitted);
    }

    [Fact]
    public void Ups_output_off_emits_only_os_shutdown_action()
    {
        var time = CreateTime();
        var policy = new ShutdownPolicy(
            new ShutdownPolicyOptions { UpsOutput = UpsOutputMode.Off },
            Array.Empty<DelayOption>(),
            time);
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(120));
        _ = policy.Tick();

        var commit = policy.CommitShutdown();

        var action = Assert.Single(commit.Actions);
        Assert.Equal(PolicyActionKind.OsShutdown, action.Kind);
        Assert.Null(action.Command);
    }

    [Fact]
    public void Configured_output_delay_uses_the_matching_capability_option()
    {
        var time = CreateTime();
        var custom = new DelayOption("custom-two-minute", TimeSpan.FromMinutes(2));
        var policy = new ShutdownPolicy(
            new ShutdownPolicyOptions { UpsOutputDelayMinutes = 2 },
            [custom],
            time);
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(120));
        _ = policy.Tick();

        var commit = policy.CommitShutdown();

        var command = Assert.IsType<UpsCommand>(commit.Actions[0].Command);
        Assert.Equal(custom, command.Delay);
    }

    [Fact]
    public void Commit_before_shutdown_is_scheduled_is_a_noop()
    {
        var (policy, _) = Create();
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));

        var commit = policy.CommitShutdown();

        AssertSame(PolicyUpdate.Empty, commit);
        Assert.Equal(PolicyState.OnBattery, policy.State);
        Assert.False(policy.ShutdownCommitted);
    }

    [Fact]
    public void Stale_sample_is_ignored_but_deadline_still_expires()
    {
        var (policy, time) = Create();
        var onBattery = Snapshot(UpsFlags.OnBattery);
        _ = policy.Observe(onBattery);
        time.Advance(TimeSpan.FromSeconds(30));

        var stale = policy.Observe(new SamplerState(onBattery, IsStale: true, LastError: "offline"));

        AssertSame(PolicyUpdate.Empty, stale);
        Assert.Equal(PolicyState.OnBattery, policy.State);

        time.Advance(TimeSpan.FromSeconds(90));
        var expired = policy.Observe(new SamplerState(onBattery, IsStale: true, LastError: "offline"));

        AssertKinds(expired, PolicyEventKind.ShutdownScheduled);
        Assert.Equal(PolicyState.ShuttingDown, policy.State);
    }

    [Fact]
    public void First_stale_sample_without_latest_is_ignored()
    {
        var (policy, _) = Create();

        var update = policy.Observe(new SamplerState(null, IsStale: true, LastError: "offline"));

        AssertSame(PolicyUpdate.Empty, update);
        Assert.Equal(PolicyState.OnMains, policy.State);
    }

    [Fact]
    public void Outage_cycle_resets_policy_for_a_later_outage()
    {
        var (policy, time) = Create();
        _ = policy.Observe(Snapshot(UpsFlags.OnBattery));
        time.Advance(TimeSpan.FromSeconds(10));
        _ = policy.Observe(Snapshot(UpsFlags.None));
        time.Advance(TimeSpan.FromSeconds(10));

        var secondLoss = policy.Observe(Snapshot(UpsFlags.OnBattery));

        AssertKinds(secondLoss, PolicyEventKind.PowerLost);
        Assert.Equal(time.GetUtcNow(), policy.OutageStartedAt);
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(120), policy.ShutdownDeadline);
    }

    [Fact]
    public void Event_wire_names_match_documented_event_names()
    {
        Assert.Equal("power_lost", PolicyEventKind.PowerLost.WireName());
        Assert.Equal("power_restored", PolicyEventKind.PowerRestored.WireName());
        Assert.Equal("battery_low", PolicyEventKind.BatteryLow.WireName());
        Assert.Equal("shutdown_scheduled", PolicyEventKind.ShutdownScheduled.WireName());
        Assert.Equal("shutdown_cancelled", PolicyEventKind.ShutdownCancelled.WireName());
        Assert.Equal("shutdown_started", PolicyEventKind.ShutdownStarted.WireName());
        Assert.Equal("ups_fault", PolicyEventKind.UpsFault.WireName());
        Assert.Equal("self_test_started", PolicyEventKind.SelfTestStarted.WireName());
        Assert.Equal("self_test_finished", PolicyEventKind.SelfTestFinished.WireName());
        Assert.Throws<ArgumentOutOfRangeException>(() => ((PolicyEventKind)99).WireName());
    }

    private static (ShutdownPolicy Policy, FakeTimeProvider Time) Create(ShutdownPolicyOptions? options = null)
    {
        var time = CreateTime();
        var policy = new ShutdownPolicy(options ?? new ShutdownPolicyOptions(), Delays, time);
        return (policy, time);
    }

    private static FakeTimeProvider CreateTime()
    {
        return new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    private static UpsSnapshot Snapshot(UpsFlags flags)
    {
        return new UpsSnapshot(
            DateTimeOffset.UnixEpoch,
            237.0,
            0.0,
            237.0,
            37,
            50.0,
            13.4,
            29.0,
            null,
            null,
            flags,
            UpsStatusTokens.Derive(flags, 237.0, 237.0));
    }

    private static void AssertKinds(PolicyUpdate update, params PolicyEventKind[] expected)
    {
        var actual = new PolicyEventKind[update.Events.Count];
        for (var i = 0; i < update.Events.Count; i++)
        {
            actual[i] = update.Events[i].Kind;
        }

        Assert.Equal(expected, actual);
    }

    private static void AssertSame(PolicyUpdate expected, PolicyUpdate actual)
    {
        Assert.Empty(actual.Events);
        Assert.Empty(actual.Actions);
        Assert.Same(expected, actual);
    }
}
