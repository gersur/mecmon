namespace Mecmon.Core;

public enum PolicyState
{
    OnMains,
    OnBattery,
    ShuttingDown,
}

public enum PolicyEventKind
{
    PowerLost,
    PowerRestored,
    BatteryLow,
    ShutdownScheduled,
    ShutdownCancelled,
    ShutdownStarted,
    UpsFault,
    SelfTestStarted,
    SelfTestFinished,
}

public static class PolicyEventKindExtensions
{
    public static IReadOnlyList<string> AllWireNames { get; } =
    [
        "power_lost",
        "power_restored",
        "battery_low",
        "shutdown_scheduled",
        "shutdown_cancelled",
        "shutdown_started",
        "ups_fault",
        "self_test_started",
        "self_test_finished",
    ];

    public static string WireName(this PolicyEventKind kind) => kind switch
    {
        PolicyEventKind.PowerLost => "power_lost",
        PolicyEventKind.PowerRestored => "power_restored",
        PolicyEventKind.BatteryLow => "battery_low",
        PolicyEventKind.ShutdownScheduled => "shutdown_scheduled",
        PolicyEventKind.ShutdownCancelled => "shutdown_cancelled",
        PolicyEventKind.ShutdownStarted => "shutdown_started",
        PolicyEventKind.UpsFault => "ups_fault",
        PolicyEventKind.SelfTestStarted => "self_test_started",
        PolicyEventKind.SelfTestFinished => "self_test_finished",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown policy event kind."),
    };

    public static bool IsWireName(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        for (var i = 0; i < AllWireNames.Count; i++)
        {
            if (string.Equals(AllWireNames[i], value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

public sealed record PolicyEvent(
    PolicyEventKind Kind,
    DateTimeOffset Timestamp,
    string? Detail = null,
    TimeSpan? Duration = null);

public enum PolicyActionKind
{
    UpsOutputOff,
    OsShutdown,
}

public sealed record PolicyAction(PolicyActionKind Kind, UpsCommand? Command = null)
{
    public static PolicyAction ShutdownOs { get; } = new(PolicyActionKind.OsShutdown);

    public static PolicyAction OutputOff(UpsCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new PolicyAction(PolicyActionKind.UpsOutputOff, command);
    }
}

public sealed record PolicyUpdate(IReadOnlyList<PolicyEvent> Events, IReadOnlyList<PolicyAction> Actions)
{
    private static readonly PolicyUpdate EmptyInstance = new(
        Array.Empty<PolicyEvent>(),
        Array.Empty<PolicyAction>());

    public static PolicyUpdate Empty => EmptyInstance;
}
