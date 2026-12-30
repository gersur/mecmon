namespace Mecmon.Core;

public sealed record ProbeResult
{
    private ProbeResult(bool matched, string? reason)
    {
        Matched = matched;
        Reason = reason;
    }

    public bool Matched { get; }

    public string? Reason { get; }

    public static ProbeResult Match { get; } = new(true, null);

    public static ProbeResult NotMatched(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new ProbeResult(false, reason);
    }
}
