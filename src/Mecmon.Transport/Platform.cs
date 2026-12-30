using Mecmon.Core;

namespace Mecmon.Transport;

public static class DeviceEnumerators
{
    public static IDeviceEnumerator CreateDefault()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsHidDeviceEnumerator();
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxUsbfsDeviceEnumerator();
        }

        throw new PlatformNotSupportedException("Device enumeration is supported on Windows and Linux.");
    }
}

public sealed class PlatformTransportFactory : ITransportFactory
{
    public IUpsTransport Open(DeviceDescriptor device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (device.TransportKind != TransportKind.Hid)
        {
            throw new NotSupportedException(
                FormattableString.Invariant($"Transport kind '{device.TransportKind}' is not supported."));
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsHidTransport(device);
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxUsbfsTransport(device);
        }

        throw new PlatformNotSupportedException("USB HID transports are supported on Windows and Linux.");
    }
}
