using Mecmon.Core;

namespace Mecmon.Storage;

public sealed record HistorySample(
    DateTimeOffset Timestamp,
    double? InputVoltage,
    double? InputFaultVoltage,
    double? OutputVoltage,
    int? LoadPercent,
    double? FrequencyHz,
    double? BatteryVoltage,
    double? TemperatureC,
    UpsFlags Flags)
{
    public static HistorySample FromSnapshot(UpsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new HistorySample(
            snapshot.Timestamp,
            snapshot.InputVoltage,
            snapshot.InputFaultVoltage,
            snapshot.OutputVoltage,
            snapshot.LoadPercent,
            snapshot.FrequencyHz,
            snapshot.BatteryVoltage,
            snapshot.TemperatureC,
            snapshot.Flags);
    }
}

public sealed record HistoryEventEntry(DateTimeOffset Timestamp, string Kind, string? Detail);

public sealed record HistoryEvent(long Id, DateTimeOffset Timestamp, string Kind, string? Detail);

public sealed record HistoryEventQuery(
    DateTimeOffset From,
    DateTimeOffset To,
    string? Search,
    string? Severity,
    string? Module,
    string SortBy,
    bool Descending,
    int Offset,
    int Limit);

public sealed record HistoryEventPage(IReadOnlyList<HistoryEvent> Events, long TotalCount);

public sealed record HistoryStats(
    long CurrentSizeBytes,
    long SampleCount,
    DateTimeOffset? OldestSample,
    DateTimeOffset? NewestSample,
    long EventCount);

public sealed record RetentionResult(int DeletedSamples, int DeletedEvents, long CurrentSizeBytes);
