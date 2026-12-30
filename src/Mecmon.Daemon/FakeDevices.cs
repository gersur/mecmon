using Mecmon.Core;
using Mecmon.Transport;

namespace Mecmon.Daemon;

internal static class FakeDeviceSupport
{
    private const string Product = "MEC0003";
    private const string Firmware = "# V3.8";
    private const string Q1Nominal = "(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000\r";

    public static DeviceDescriptor Descriptor { get; } = new(
        "fake://mec0003",
        0x0001,
        0x0000,
        Product,
        "FAKE",
        TransportKind.Hid);

    public static byte[] Respond(ushort index, ushort wireLength)
    {
        return index switch
        {
            0x01 => UsbStringDescriptor.Encode(Product),
            0x03 => UsbStringDescriptor.Encode(Q1Nominal),
            0x0c => UsbStringDescriptor.Encode(Firmware),
            _ => UsbStringDescriptor.Encode("UPS No Ack"),
        };
    }
}

internal sealed class FakeUpsTransportFactory : ITransportFactory
{
    public IUpsTransport Open(DeviceDescriptor device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return new FakeTransport(device, FakeDeviceSupport.Respond);
    }
}

internal sealed class FilteringDeviceEnumerator : IDeviceEnumerator
{
    private readonly IDeviceEnumerator _inner;
    private readonly ushort _vendorId;
    private readonly ushort _productId;

    public FilteringDeviceEnumerator(IDeviceEnumerator inner, ushort vendorId, ushort productId)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _vendorId = vendorId;
        _productId = productId;
    }

    public async ValueTask<IReadOnlyList<DeviceDescriptor>> EnumerateAsync(CancellationToken ct)
    {
        var devices = await _inner.EnumerateAsync(ct).ConfigureAwait(false);
        var filtered = new List<DeviceDescriptor>(devices.Count);
        for (var i = 0; i < devices.Count; i++)
        {
            var device = devices[i];
            if (device.VendorId == _vendorId && device.ProductId == _productId)
            {
                filtered.Add(device);
            }
        }

        return filtered;
    }
}
