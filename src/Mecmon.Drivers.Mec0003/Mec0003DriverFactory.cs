using Mecmon.Core;

namespace Mecmon.Drivers.Mec0003;

public sealed class Mec0003DriverFactory : IUpsDriverFactory
{
    private const string ProductName = "MEC0003";

    private static readonly DriverInfo FactoryInfo = new(
        DisplayName: "MEC0003 (Mega(USB))",
        ProtocolFamily: "megatec-q1-usb-string-descriptor",
        DocumentationUri: new Uri("https://github.com/gersur/mecmon/blob/master/docs/protocol.md", UriKind.Absolute),
        Pacing: new DriverPacing(TimeSpan.FromMilliseconds(500), 1));

    public string DriverId => Mec0003DriverInfo.DriverId;

    public DriverInfo Info => FactoryInfo;

    public bool Matches(DeviceDescriptor device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.TransportKind == TransportKind.Hid &&
               device.VendorId == 0x0001 &&
               device.ProductId == 0x0000 &&
               !string.IsNullOrEmpty(device.Product) &&
               device.Product.Contains(ProductName, StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask<ProbeResult> ProbeAsync(IUpsTransport transport, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transport);
        if (transport is not IHidTransport hid)
        {
            return ProbeResult.NotMatched("mec0003 requires an HID string-descriptor transport.");
        }

        ct.ThrowIfCancellationRequested();

        var productDescriptor = await hid.GetStringDescriptorAsync(
            Mec0003Commands.ProductIndex,
            Mec0003Commands.DescriptorLength,
            ct).ConfigureAwait(false);
        if (!UsbStringDescriptor.TryDecode(productDescriptor, out var product) ||
            !string.Equals(product, ProductName, StringComparison.Ordinal))
        {
            return ProbeResult.NotMatched("String descriptor 1 did not report MEC0003.");
        }

        var statusDescriptor = await hid.GetStringDescriptorAsync(
            Mec0003Commands.StatusIndex,
            Mec0003Commands.DescriptorLength,
            ct).ConfigureAwait(false);
        if (!UsbStringDescriptor.TryDecode(statusDescriptor, out var reply) ||
            !Q1Parser.TryParse(reply, out var reading) ||
            reading.IsAllZero)
        {
            return ProbeResult.NotMatched("Q1 status reply was missing, invalid, or all-zero.");
        }

        return ProbeResult.Match;
    }

    public IUpsDriver Create(DeviceDescriptor device, IUpsTransport transport, DriverOptions options)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(options);
        if (transport is not IHidTransport hid)
        {
            throw new NotSupportedException("mec0003 requires an HID string-descriptor transport.");
        }

        return new Mec0003Driver(hid);
    }
}
