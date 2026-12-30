using System.Collections.Frozen;
using Mecmon.Core;

namespace Mecmon.Drivers.Mec0003;

internal static class Mec0003Capabilities
{
    private static readonly FrozenSet<UpsMeasurement> SupportedMeasurements = FrozenSet.ToFrozenSet<UpsMeasurement>(
    [
        UpsMeasurement.InputVoltage,
        UpsMeasurement.InputFaultVoltage,
        UpsMeasurement.OutputVoltage,
        UpsMeasurement.LoadPercent,
        UpsMeasurement.FrequencyHz,
        UpsMeasurement.BatteryVoltage,
        UpsMeasurement.TemperatureC,
    ]);

    private static readonly FrozenSet<UpsCommand> SupportedCommands = FrozenSet.ToFrozenSet<UpsCommand>(
    [
        UpsCommand.BatteryTestQuick,
        UpsCommand.BatteryTestTimed,
        UpsCommand.BatteryTestDeep,
        UpsCommand.CancelTest,
        UpsCommand.ToggleBeeper,
        UpsCommand.OutputOff,
        UpsCommand.CancelOutputOff,
    ]);

    public static UpsCapabilities Instance { get; } = new(
        SupportedMeasurements,
        SupportedCommands,
        Mec0003Commands.OutputOffDelays,
        CanCancelOutputOff: false);
}
