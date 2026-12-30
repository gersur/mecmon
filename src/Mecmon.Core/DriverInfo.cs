namespace Mecmon.Core;

public sealed record DriverPacing(TimeSpan MinInterval, int MaxInFlight);

public sealed record DriverInfo(
    string DisplayName,
    string ProtocolFamily,
    Uri DocumentationUri,
    DriverPacing Pacing);

public sealed record DriverOptions
{
    public static DriverOptions Default { get; } = new();
}
