namespace Mecmon.Core;

public enum UpsCommandKind
{
    BatteryTestQuick,
    BatteryTestTimed,
    BatteryTestDeep,
    CancelTest,
    ToggleBeeper,
    OutputOff,
    CancelOutputOff,
}

public sealed record UpsCommand
{
    private UpsCommand(UpsCommandKind kind, int? minutes = null, DelayOption? delay = null)
    {
        Kind = kind;
        Minutes = minutes;
        Delay = delay;
    }

    public UpsCommandKind Kind { get; }

    public int? Minutes { get; }

    public DelayOption? Delay { get; }

    public static UpsCommand BatteryTestQuick { get; } = new(UpsCommandKind.BatteryTestQuick);

    public static UpsCommand BatteryTestTimed { get; } = new(UpsCommandKind.BatteryTestTimed);

    public static UpsCommand BatteryTestDeep { get; } = new(UpsCommandKind.BatteryTestDeep);

    public static UpsCommand CancelTest { get; } = new(UpsCommandKind.CancelTest);

    public static UpsCommand ToggleBeeper { get; } = new(UpsCommandKind.ToggleBeeper);

    public static UpsCommand OutputOff { get; } = new(UpsCommandKind.OutputOff);

    public static UpsCommand CancelOutputOff { get; } = new(UpsCommandKind.CancelOutputOff);

    public static UpsCommand TimedBatteryTest(int minutes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minutes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minutes, 99);
        return new UpsCommand(UpsCommandKind.BatteryTestTimed, minutes);
    }

    public static UpsCommand OutputOffAfter(DelayOption delay)
    {
        ArgumentNullException.ThrowIfNull(delay);
        return new UpsCommand(UpsCommandKind.OutputOff, delay: delay);
    }
}
