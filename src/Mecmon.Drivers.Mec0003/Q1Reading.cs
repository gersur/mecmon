using Mecmon.Core;

namespace Mecmon.Drivers.Mec0003;

public sealed record Q1Reading(
    double InputVoltage,
    double InputFaultVoltage,
    double OutputVoltage,
    int LoadPercent,
    double FrequencyHz,
    double BatteryVoltage,
    double TemperatureC,
    UpsFlags Flags,
    bool IsAllZero);
