namespace Mecmon.Core;

public interface IUpsTransport : IAsyncDisposable
{
    DeviceDescriptor Device { get; }
}

public interface IHidTransport : IUpsTransport
{
    ValueTask<byte[]> GetStringDescriptorAsync(ushort index, ushort wireLength, CancellationToken ct);

    ValueTask<byte[]> GetFeatureReportAsync(byte reportId, int length, CancellationToken ct);

    ValueTask SetFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken ct);

    ValueTask<byte[]> ReadInputReportAsync(byte reportId, int length, CancellationToken ct);
}

public interface ISerialTransport : IUpsTransport
{
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct);

    ValueTask<byte[]> ReadUntilAsync(byte terminator, TimeSpan timeout, CancellationToken ct);
}

public interface IDeviceEnumerator
{
    ValueTask<IReadOnlyList<DeviceDescriptor>> EnumerateAsync(CancellationToken ct);
}

public interface ITransportFactory
{
    IUpsTransport Open(DeviceDescriptor device);
}
