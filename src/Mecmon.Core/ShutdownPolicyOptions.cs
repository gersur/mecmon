using System.Text.Json.Serialization;

namespace Mecmon.Core;

public enum UpsOutputMode
{
    [JsonStringEnumMemberName("off")]
    Off,

    [JsonStringEnumMemberName("stayOff")]
    StayOff,
}

public sealed record ShutdownPolicyOptions
{
    public int OnBatteryGraceSeconds { get; init; } = 120;

    public int OnBatteryLowSeconds { get; init; }

    public bool DryRun { get; init; }

    public UpsOutputMode UpsOutput { get; init; } = UpsOutputMode.StayOff;

    public int UpsOutputDelayMinutes { get; init; } = 3;

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(OnBatteryGraceSeconds);
        ArgumentOutOfRangeException.ThrowIfNegative(OnBatteryLowSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(UpsOutputDelayMinutes);

        if (UpsOutput is not (UpsOutputMode.Off or UpsOutputMode.StayOff))
        {
            throw new ArgumentOutOfRangeException(
                nameof(UpsOutput),
                UpsOutput,
                "Unknown UPS output mode.");
        }
    }
}
