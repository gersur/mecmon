using Mecmon.Core;
using Mecmon.Transport;

namespace Mecmon.Transport.Tests;

public sealed class LinuxUsbfsTransportTests
{
    [Fact]
    public async Task Ioctl_failure_is_wrapped_as_a_transport_exception()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var device = new DeviceDescriptor("/dev/null", 0x0001, 0x0000, "MEC0003", null, TransportKind.Hid);
        await using var transport = new LinuxUsbfsTransport(device);
        var caught = false;

        try
        {
            _ = await transport.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None);
        }
        catch (UpsTransportException)
        {
            caught = true;
        }

        Assert.True(caught);
    }
}
