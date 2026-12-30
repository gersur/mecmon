namespace Mecmon.Core;

public sealed record UpsSnapshot(
    DateTimeOffset Timestamp,
    double? InputVoltage,
    double? InputFaultVoltage,
    double? OutputVoltage,
    int? LoadPercent,
    double? FrequencyHz,
    double? BatteryVoltage,
    double? TemperatureC,
    double? BatteryChargePercent,
    TimeSpan? RuntimeRemaining,
    UpsFlags Flags,
    IReadOnlySet<string> StatusTokens);
