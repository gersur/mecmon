namespace Mecmon.Core;

public sealed record UpsIdentity(string? Model, string? Firmware, string? Serial, string? Manufacturer)
{
    public static UpsIdentity Unknown { get; } = new(null, null, null, null);
}
