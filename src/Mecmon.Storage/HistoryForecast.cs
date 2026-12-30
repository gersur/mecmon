using Mecmon.Core;

namespace Mecmon.Storage;

public sealed record HistoryForecast(
    TimeSpan SampleInterval,
    double BytesPerRow,
    double RowsPerDay,
    double DataBytesPerDay,
    double MaxDays,
    int MaxSizeMb,
    int? ConfiguredRetentionDays,
    double EffectiveRetentionDays)
{
    public const double DefaultBytesPerRow = 29.3;

    public static HistoryForecast Compute(TimeSpan sampleInterval, HistoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        if (sampleInterval < TimeSpan.FromSeconds(1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleInterval),
                sampleInterval,
                "Sample interval must be at least 1 second.");
        }

        var rowsPerDay = 86400.0 / sampleInterval.TotalSeconds;
        var dataBytesPerDay = rowsPerDay * DefaultBytesPerRow;
        var capacityBytes = options.MaxSizeMb * 1024.0 * 1024.0;
        var maxDays = capacityBytes / dataBytesPerDay;
        var effectiveRetention = options.RetentionDays is { } requested
            ? Math.Min(requested, maxDays)
            : maxDays;

        return new HistoryForecast(
            sampleInterval,
            DefaultBytesPerRow,
            rowsPerDay,
            dataBytesPerDay,
            maxDays,
            options.MaxSizeMb,
            options.RetentionDays,
            effectiveRetention);
    }
}
