using Mecmon.Core;
using Mecmon.Transport;

namespace Mecmon.Transport.Tests;

internal static class TransportTestDevices
{
    public static DeviceDescriptor Hid { get; } = new(
        @"\\?\hid#vid_0001&pid_0000#test",
        0x0001,
        0x0000,
        "MEC0003",
        null,
        TransportKind.Hid);
}

public sealed class FakeTransportTests
{
    [Fact]
    public async Task Respond_returns_encoded_descriptors_and_records_requests()
    {
        var transport = new FakeTransport(TransportTestDevices.Hid)
            .Respond(0x03, "(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000");

        var descriptor = await transport.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None);

        Assert.True(UsbStringDescriptor.TryDecode(descriptor, out var text));
        Assert.Equal("(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000", text);
        Assert.Equal([(0x03, 0x66)], transport.Requests);
    }

    [Fact]
    public async Task Handler_overrides_configured_responses()
    {
        var transport = new FakeTransport(TransportTestDevices.Hid, (index, length) =>
            UsbStringDescriptor.Encode($"index={index};len={length}"));

        var descriptor = await transport.GetStringDescriptorAsync(0x0c, 0x66, CancellationToken.None);

        Assert.True(UsbStringDescriptor.TryDecode(descriptor, out var text));
        Assert.Equal("index=12;len=102", text);
    }

    [Fact]
    public async Task Missing_response_throws_transport_exception()
    {
        var transport = new FakeTransport(TransportTestDevices.Hid);

        await Assert.ThrowsAsync<UpsTransportException>(
            async () => await transport.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None));
    }

    [Fact]
    public async Task Cancellation_is_honored()
    {
        var transport = new FakeTransport(TransportTestDevices.Hid);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await transport.GetStringDescriptorAsync(0x03, 0x66, cts.Token));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Dispose_is_idempotent_and_blocks_further_requests()
    {
        var transport = new FakeTransport(TransportTestDevices.Hid).Respond(0x03, "ok");

        await transport.DisposeAsync();
        await transport.DisposeAsync();

        Assert.Equal(1, transport.DisposeCount);
        await Assert.ThrowsAsync<ObjectDisposedException>(
            async () => await transport.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None));
    }

    [Fact]
    public async Task Hid_report_methods_are_not_supported()
    {
        var transport = new FakeTransport(TransportTestDevices.Hid);

        await Assert.ThrowsAsync<NotSupportedException>(
            async () => await transport.GetFeatureReportAsync(1, 8, CancellationToken.None));
        await Assert.ThrowsAsync<NotSupportedException>(
            async () => await transport.SetFeatureReportAsync(1, new byte[] { 1 }, CancellationToken.None));
        await Assert.ThrowsAsync<NotSupportedException>(
            async () => await transport.ReadInputReportAsync(1, 8, CancellationToken.None));
    }

    [Fact]
    public async Task Fake_device_enumerator_returns_a_snapshot_of_devices()
    {
        var devices = new List<DeviceDescriptor> { TransportTestDevices.Hid };
        var enumerator = new FakeDeviceEnumerator(devices);
        devices.Clear();

        var result = await enumerator.EnumerateAsync(CancellationToken.None);

        Assert.Single(result);
    }

    [Fact]
    public async Task Fake_device_enumerator_honors_cancellation()
    {
        var enumerator = new FakeDeviceEnumerator(Array.Empty<DeviceDescriptor>());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await enumerator.EnumerateAsync(cts.Token));
    }
}

public sealed class HidDevicePathTests
{
    [Theory]
    [InlineData(@"\\?\hid#vid_0001&pid_0000#7&abc&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", 0x0001, 0x0000)]
    [InlineData(@"\\?\HID#VID_000A&PID_00B2#instance", 0x000A, 0x00B2)]
    public void Parses_vid_and_pid_from_hid_paths(string path, int expectedVendor, int expectedProduct)
    {
        var parsed = HidDevicePath.TryParseVidPid(path, out var vendorId, out var productId);

        Assert.True(parsed);
        Assert.Equal(expectedVendor, vendorId);
        Assert.Equal(expectedProduct, productId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-ids-here")]
    [InlineData("vid_001&pid_0000")]
    [InlineData("vid_0001&pid_000")]
    [InlineData("vid_ZZZZ&pid_0000")]
    public void Rejects_paths_without_valid_ids(string path)
    {
        var parsed = HidDevicePath.TryParseVidPid(path, out var vendorId, out var productId);

        Assert.False(parsed);
        Assert.Equal(0, vendorId);
        Assert.Equal(0, productId);
    }
}

public sealed class PlatformTests
{
    [Fact]
    public void Transport_factory_rejects_unsupported_kinds_and_null()
    {
        var factory = new PlatformTransportFactory();

        Assert.Throws<ArgumentNullException>(() => factory.Open(null!));
        Assert.Throws<NotSupportedException>(
            () => factory.Open(TransportTestDevices.Hid with { TransportKind = TransportKind.Serial }));
    }

    [Fact]
    public void Windows_transport_wraps_open_failures()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var device = TransportTestDevices.Hid with
        {
            Path = @"\\?\hid#vid_0001&pid_0000#missing#{4d1e55b2-f16f-11cf-88cb-001111000030}",
        };
        UpsTransportException? caught = null;
        try
        {
            _ = new WindowsHidTransport(device);
        }
        catch (UpsTransportException ex)
        {
            caught = ex;
        }

        Assert.NotNull(caught);
        Assert.Contains("Cannot open HID device", caught.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_enumerator_matches_the_platform()
    {
        var enumerator = DeviceEnumerators.CreateDefault();

        if (OperatingSystem.IsWindows())
        {
            Assert.IsType<WindowsHidDeviceEnumerator>(enumerator);
        }
        else if (OperatingSystem.IsLinux())
        {
            Assert.IsType<LinuxUsbfsDeviceEnumerator>(enumerator);
        }
    }
}
