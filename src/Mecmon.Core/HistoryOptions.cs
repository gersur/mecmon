namespace Mecmon.Core;

public sealed record HistoryOptions
{
    public const int MaxAllowedSizeMb = 50;

    public bool Enabled { get; init; } = true;

    public int MaxSizeMb { get; init; } = MaxAllowedSizeMb;

    public int? RetentionDays { get; init; }

    public int BatchCommitSeconds { get; init; } = 30;

    public void Validate()
    {
        if (MaxSizeMb is < 1 or > MaxAllowedSizeMb)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxSizeMb),
                MaxSizeMb,
                $"history.maxSizeMb must be between 1 and {MaxAllowedSizeMb}.");
        }

        if (RetentionDays is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RetentionDays),
                RetentionDays,
                "history.retentionDays must be positive when set.");
        }

        if (BatchCommitSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(BatchCommitSeconds),
                BatchCommitSeconds,
                "history.batchCommitSeconds must be at least 1 second.");
        }
    }
}
