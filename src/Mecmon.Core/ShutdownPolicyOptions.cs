namespace Mecmon.Core;

public enum UpsOutputMode
{
    Off,
    StayOff,
}

public sealed record ShutdownPolicyOptions
{
    public int OnBatteryGraceSeconds { get; init; } = 120;

    public int OnBatteryLowSeconds { get; init; }

    public bool DryRun { get; init; }

    public UpsOutputMode UpsOutput { get; init; } = UpsOutputMode.StayOff;

    public int UpsOutputDelayMinutes { get; init; } = 3;
}
