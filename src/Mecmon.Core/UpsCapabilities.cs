namespace Mecmon.Core;

public sealed record UpsCapabilities(
    IReadOnlySet<UpsMeasurement> Measurements,
    IReadOnlySet<UpsCommand> Commands,
    IReadOnlyList<DelayOption> OutputOffDelays,
    bool CanCancelOutputOff);
