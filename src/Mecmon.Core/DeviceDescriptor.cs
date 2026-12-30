namespace Mecmon.Core;

public enum TransportKind
{
    Hid,
    Serial,
    Fake,
}

public sealed record DeviceDescriptor(
    string Path,
    ushort VendorId,
    ushort ProductId,
    string Product,
    string? Serial,
    TransportKind TransportKind);
