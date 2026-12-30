namespace Mecmon.Core;

public sealed class ShutdownPolicy
{
    private readonly ShutdownPolicyOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly DelayOption? _outputOffDelay;
    private PolicyState _state = PolicyState.OnMains;
    private DateTimeOffset _stateSince;
    private DateTimeOffset? _outageStartedAt;
    private DateTimeOffset? _deadline;
    private DateTimeOffset? _shutdownScheduledAt;
    private bool _deadlineIsBatteryLow;
    private bool _batteryLowReported;
    private bool _batteryLowApplied;
    private bool _lastFault;
    private bool _lastSelfTest;
    private bool _shutdownCommitted;

    public ShutdownPolicy(
        ShutdownPolicyOptions options,
        IReadOnlyList<DelayOption> outputOffDelays,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(outputOffDelays);
        ArgumentOutOfRangeException.ThrowIfNegative(options.OnBatteryGraceSeconds);
        ArgumentOutOfRangeException.ThrowIfNegative(options.OnBatteryLowSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.UpsOutputDelayMinutes);

        if (options.UpsOutput is not (UpsOutputMode.Off or UpsOutputMode.StayOff))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.UpsOutput,
                "Unknown UPS output mode.");
        }

        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _stateSince = _timeProvider.GetUtcNow();

        if (options.UpsOutput == UpsOutputMode.StayOff)
        {
            var wanted = TimeSpan.FromMinutes(options.UpsOutputDelayMinutes);
            _outputOffDelay = FindDelay(outputOffDelays, wanted);
            if (_outputOffDelay is null)
            {
                throw new ArgumentException(
                    $"No output-off delay option matches {options.UpsOutputDelayMinutes} minute(s).",
                    nameof(outputOffDelays));
            }
        }
    }

    public ShutdownPolicyOptions Options => _options;

    public PolicyState State => _state;

    public DateTimeOffset StateSince => _stateSince;

    public DateTimeOffset? OutageStartedAt => _outageStartedAt;

    public DateTimeOffset? ShutdownDeadline => _deadline;

    public DateTimeOffset? ShutdownScheduledAt => _shutdownScheduledAt;

    public bool ShutdownCommitted => _shutdownCommitted;

    public PolicyUpdate Observe(SamplerState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.IsStale || state.Latest is null)
        {
            return Tick();
        }

        return Observe(state.Latest);
    }

    public PolicyUpdate Observe(UpsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var now = _timeProvider.GetUtcNow();
        var events = new List<PolicyEvent>();
        var flags = snapshot.Flags;
        var selfTest = flags.HasFlag(UpsFlags.SelfTest);

        if (selfTest != _lastSelfTest)
        {
            events.Add(new PolicyEvent(
                selfTest ? PolicyEventKind.SelfTestStarted : PolicyEventKind.SelfTestFinished,
                now));
            _lastSelfTest = selfTest;
        }

        var fault = flags.HasFlag(UpsFlags.Fault);
        if (fault != _lastFault)
        {
            if (fault)
            {
                events.Add(new PolicyEvent(PolicyEventKind.UpsFault, now));
            }

            _lastFault = fault;
        }

        if (!selfTest)
        {
            var mainsFailed = flags.HasFlag(UpsFlags.OnBattery);
            var batteryLow = flags.HasFlag(UpsFlags.BatteryLow);

            switch (_state)
            {
                case PolicyState.OnMains:
                    if (mainsFailed)
                    {
                        EnterOnBattery(now, events);
                        if (batteryLow)
                        {
                            ApplyBatteryLow(now);
                        }
                    }

                    break;

                case PolicyState.OnBattery:
                    if (!mainsFailed)
                    {
                        RestoreMains(now, events);
                    }
                    else if (batteryLow && !_batteryLowApplied)
                    {
                        ApplyBatteryLow(now);
                    }

                    break;

                case PolicyState.ShuttingDown:
                    if (!mainsFailed)
                    {
                        RestoreMains(now, events);
                    }

                    break;
            }

            if (batteryLow != _batteryLowReported)
            {
                if (batteryLow)
                {
                    events.Add(new PolicyEvent(PolicyEventKind.BatteryLow, now));
                }

                _batteryLowReported = batteryLow;
            }
        }

        EvaluateDeadline(now, events);
        return BuildUpdate(events, Array.Empty<PolicyAction>());
    }

    public PolicyUpdate Tick()
    {
        var now = _timeProvider.GetUtcNow();
        var events = new List<PolicyEvent>();
        EvaluateDeadline(now, events);
        return BuildUpdate(events, Array.Empty<PolicyAction>());
    }

    public PolicyUpdate CommitShutdown()
    {
        if (_state != PolicyState.ShuttingDown || _shutdownCommitted)
        {
            return PolicyUpdate.Empty;
        }

        var now = _timeProvider.GetUtcNow();
        _shutdownCommitted = true;
        var events = new List<PolicyEvent>
        {
            new(PolicyEventKind.ShutdownStarted, now, _options.DryRun ? "dry-run" : null),
        };

        if (_options.DryRun)
        {
            return BuildUpdate(events, Array.Empty<PolicyAction>());
        }

        var actions = new List<PolicyAction>(2);
        if (_options.UpsOutput == UpsOutputMode.StayOff && _outputOffDelay is not null)
        {
            actions.Add(PolicyAction.OutputOff(UpsCommand.OutputOffAfter(_outputOffDelay)));
        }

        actions.Add(PolicyAction.ShutdownOs);
        return BuildUpdate(events, actions);
    }

    private static DelayOption? FindDelay(IReadOnlyList<DelayOption> delays, TimeSpan wanted)
    {
        for (var i = 0; i < delays.Count; i++)
        {
            var delay = delays[i];
            if (delay is not null && delay.Delay == wanted)
            {
                return delay;
            }
        }

        return null;
    }

    private static PolicyUpdate BuildUpdate(
        List<PolicyEvent> events,
        IReadOnlyList<PolicyAction> actions)
    {
        if (events.Count == 0 && actions.Count == 0)
        {
            return PolicyUpdate.Empty;
        }

        return new PolicyUpdate(events.AsReadOnly(), actions);
    }

    private void EnterOnBattery(DateTimeOffset now, List<PolicyEvent> events)
    {
        _state = PolicyState.OnBattery;
        _stateSince = now;
        _outageStartedAt = now;
        _deadline = now + TimeSpan.FromSeconds(_options.OnBatteryGraceSeconds);
        _deadlineIsBatteryLow = false;
        _batteryLowApplied = false;
        events.Add(new PolicyEvent(PolicyEventKind.PowerLost, now));
    }

    private void ApplyBatteryLow(DateTimeOffset now)
    {
        _batteryLowApplied = true;
        var lowDeadline = now + TimeSpan.FromSeconds(_options.OnBatteryLowSeconds);
        if (_deadline is null || lowDeadline < _deadline)
        {
            _deadline = lowDeadline;
            _deadlineIsBatteryLow = true;
        }
    }

    private void RestoreMains(DateTimeOffset now, List<PolicyEvent> events)
    {
        var duration = _outageStartedAt is { } started ? now - started : (TimeSpan?)null;
        events.Add(new PolicyEvent(PolicyEventKind.PowerRestored, now, Duration: duration));

        _outageStartedAt = null;
        _deadline = null;
        _deadlineIsBatteryLow = false;
        _batteryLowApplied = false;

        if (_state == PolicyState.ShuttingDown)
        {
            if (_shutdownCommitted)
            {
                return;
            }

            events.Add(new PolicyEvent(PolicyEventKind.ShutdownCancelled, now));
            _shutdownScheduledAt = null;
        }

        _state = PolicyState.OnMains;
        _stateSince = now;
    }

    private void EvaluateDeadline(DateTimeOffset now, List<PolicyEvent> events)
    {
        if (_state != PolicyState.OnBattery || _deadline is not { } deadline || now < deadline)
        {
            return;
        }

        var reason = _deadlineIsBatteryLow ? "battery_low" : "on_battery_grace";
        _state = PolicyState.ShuttingDown;
        _stateSince = now;
        _shutdownScheduledAt = now;
        _shutdownCommitted = false;
        _deadline = null;
        _deadlineIsBatteryLow = false;
        events.Add(new PolicyEvent(PolicyEventKind.ShutdownScheduled, now, reason));
    }
}
