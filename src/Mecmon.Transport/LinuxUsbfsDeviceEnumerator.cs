using System.Globalization;
using System.Runtime.Versioning;
using Mecmon.Core;

namespace Mecmon.Transport;

[SupportedOSPlatform("linux")]
public sealed class LinuxUsbfsDeviceEnumerator : IDeviceEnumerator
{
    private const string UsbDevicesPath = "/sys/bus/usb/devices";
    private const string UsbNodeRoot = "/dev/bus/usb";

    public async ValueTask<IReadOnlyList<DeviceDescriptor>> EnumerateAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string[] directories;
        try
        {
            directories = Directory.GetDirectories(UsbDevicesPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpsTransportException(
                FormattableString.Invariant($"Cannot enumerate USB devices in '{UsbDevicesPath}'."),
                ex);
        }

        Array.Sort(directories, StringComparer.Ordinal);
        var devices = new List<DeviceDescriptor>();
        foreach (var directory in directories)
        {
            ct.ThrowIfCancellationRequested();
            var vendorText = await TryReadTextAsync(Path.Combine(directory, "idVendor"), ct).ConfigureAwait(false);
            var productText = await TryReadTextAsync(Path.Combine(directory, "idProduct"), ct).ConfigureAwait(false);
            if (!TryParseHex(vendorText, out var vendorId) || !TryParseHex(productText, out var productId))
            {
                continue;
            }

            var busText = await TryReadTextAsync(Path.Combine(directory, "busnum"), ct).ConfigureAwait(false);
            var deviceText = await TryReadTextAsync(Path.Combine(directory, "devnum"), ct).ConfigureAwait(false);
            if (!int.TryParse(busText, NumberStyles.None, CultureInfo.InvariantCulture, out var bus) ||
                !int.TryParse(deviceText, NumberStyles.None, CultureInfo.InvariantCulture, out var deviceNumber))
            {
                continue;
            }

            var product = await TryReadTextAsync(Path.Combine(directory, "product"), ct).ConfigureAwait(false)
                ?? string.Empty;
            var serial = await TryReadTextAsync(Path.Combine(directory, "serial"), ct).ConfigureAwait(false);
            var nodePath = FormattableString.Invariant($"{UsbNodeRoot}/{bus:D3}/{deviceNumber:D3}");
            devices.Add(new DeviceDescriptor(nodePath, vendorId, productId, product, serial, TransportKind.Hid));
        }

        return devices;
    }

    private static bool TryParseHex(string? text, out ushort value)
    {
        return ushort.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private static async ValueTask<string?> TryReadTextAsync(string path, CancellationToken ct)
    {
        try
        {
            var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            return text.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
