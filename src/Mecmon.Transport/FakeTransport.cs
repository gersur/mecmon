using System.Collections.ObjectModel;
using Mecmon.Core;

namespace Mecmon.Transport;

public sealed class FakeTransport : IHidTransport
{
    private readonly Dictionary<ushort, byte[]> _responses = [];
    private readonly Func<ushort, ushort, byte[]>? _handler;
    private bool _disposed;

    public FakeTransport(DeviceDescriptor device)
    {
        ArgumentNullException.ThrowIfNull(device);
        Device = device;
    }

    public FakeTransport(DeviceDescriptor device, Func<ushort, ushort, byte[]> handler)
        : this(device)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handler = handler;
    }

    public DeviceDescriptor Device { get; }

    public List<(ushort Index, ushort WireLength)> Requests { get; } = [];

    public int DisposeCount { get; private set; }

    public FakeTransport Respond(ushort index, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _responses[index] = UsbStringDescriptor.Encode(text);
        return this;
    }

    public ValueTask<byte[]> GetStringDescriptorAsync(ushort index, ushort wireLength, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        Requests.Add((index, wireLength));

        if (_handler is not null)
        {
            return ValueTask.FromResult(_handler(index, wireLength));
        }

        if (_responses.TryGetValue(index, out var response))
        {
            return ValueTask.FromResult(response);
        }

        throw new UpsTransportException(
            FormattableString.Invariant($"No fake response configured for string descriptor 0x{index:X2}."));
    }

    public ValueTask<byte[]> GetFeatureReportAsync(byte reportId, int length, CancellationToken ct)
    {
        throw new NotSupportedException("HID report transfers are not supported.");
    }

    public ValueTask SetFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        throw new NotSupportedException("HID report transfers are not supported.");
    }

    public ValueTask<byte[]> ReadInputReportAsync(byte reportId, int length, CancellationToken ct)
    {
        throw new NotSupportedException("HID report transfers are not supported.");
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        DisposeCount++;
        return ValueTask.CompletedTask;
    }
}

public sealed class FakeDeviceEnumerator : IDeviceEnumerator
{
    private readonly ReadOnlyCollection<DeviceDescriptor> _devices;

    public FakeDeviceEnumerator(IEnumerable<DeviceDescriptor> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        _devices = new ReadOnlyCollection<DeviceDescriptor>(devices.ToList());
    }

    public ValueTask<IReadOnlyList<DeviceDescriptor>> EnumerateAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<DeviceDescriptor>>(_devices);
    }
}
