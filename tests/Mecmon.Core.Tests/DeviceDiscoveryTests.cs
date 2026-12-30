using Mecmon.Core;

namespace Mecmon.Core.Tests;

public sealed class DeviceDiscoveryTests
{
    private static readonly DeviceDescriptor TargetDevice = new(
        @"\\?\hid#vid_0001&pid_0000#test",
        0x0001,
        0x0000,
        "MEC0003",
        null,
        TransportKind.Hid);

    [Fact]
    public async Task Matched_device_is_probed_through_paced_transport_and_created()
    {
        var inner = new TestHidTransport();
        var factory = new TestDriverFactory();
        var transports = new TestTransportFactory(_ => inner);
        var logs = new List<string>();
        var discovery = new DeviceDiscovery(
            new IUpsDriverFactory[] { factory },
            new TestDeviceEnumerator(new[] { TargetDevice }),
            transports,
            logs.Add);

        var sessions = await discovery.DiscoverAsync(CancellationToken.None);

        var session = Assert.Single(sessions);
        Assert.Same(TargetDevice, session.Device);
        Assert.Same(factory, session.Factory);
        var probed = Assert.Single(factory.ProbedTransports);
        var created = Assert.Single(factory.CreatedTransports);
        Assert.Same(probed, created);
        Assert.NotSame(inner, probed);
        Assert.IsAssignableFrom<IHidTransport>(probed);
        Assert.Empty(logs);

        await session.DisposeAsync();
        await session.DisposeAsync();
        Assert.Equal(1, ((TestDriver)session.Driver).DisposeCount);
        Assert.Equal(1, inner.DisposeCount);
    }

    [Fact]
    public async Task Unmatched_device_is_logged_and_never_opened_or_probed()
    {
        var factory = new TestDriverFactory(matches: static _ => false);
        var transports = new TestTransportFactory(_ => new TestHidTransport());
        var logs = new List<string>();
        var discovery = new DeviceDiscovery(
            new IUpsDriverFactory[] { factory },
            new TestDeviceEnumerator(new[] { TargetDevice }),
            transports,
            logs.Add);

        var sessions = await discovery.DiscoverAsync(CancellationToken.None);

        Assert.Empty(sessions);
        Assert.Empty(transports.OpenedDevices);
        Assert.Empty(factory.ProbedTransports);
        Assert.Contains(logs, static line => line.Contains("No driver matched", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Probe_mismatch_disposes_transport_and_tries_the_next_matching_factory()
    {
        var firstInner = new TestHidTransport();
        var secondInner = new TestHidTransport();
        var firstFactory = new TestDriverFactory(
            driverId: "first",
            probe: static (_, _) => ValueTask.FromResult(ProbeResult.NotMatched("wrong product")));
        var secondFactory = new TestDriverFactory(driverId: "second");
        var innerQueue = new Queue<TestHidTransport>(new[] { firstInner, secondInner });
        var transports = new TestTransportFactory(_ => innerQueue.Dequeue());
        var logs = new List<string>();
        var discovery = new DeviceDiscovery(
            new IUpsDriverFactory[] { firstFactory, secondFactory },
            new TestDeviceEnumerator(new[] { TargetDevice }),
            transports,
            logs.Add);

        var sessions = await discovery.DiscoverAsync(CancellationToken.None);

        var session = Assert.Single(sessions);
        Assert.Same(secondFactory, session.Factory);
        Assert.Equal(1, firstInner.DisposeCount);
        Assert.Empty(firstFactory.CreatedTransports);
        Assert.Single(secondFactory.CreatedTransports);
        Assert.Contains(logs, static line => line.Contains("wrong product", StringComparison.Ordinal));
        await session.DisposeAsync();
        Assert.Equal(1, secondInner.DisposeCount);
    }

    [Fact]
    public async Task Probe_failure_is_logged_and_disposes_transport()
    {
        var inner = new TestHidTransport();
        var factory = new TestDriverFactory(
            probe: static (_, _) => throw new UpsProtocolException("bridge error"));
        var logs = new List<string>();
        var discovery = new DeviceDiscovery(
            new IUpsDriverFactory[] { factory },
            new TestDeviceEnumerator(new[] { TargetDevice }),
            new TestTransportFactory(_ => inner),
            logs.Add);

        var sessions = await discovery.DiscoverAsync(CancellationToken.None);

        Assert.Empty(sessions);
        Assert.Equal(1, inner.DisposeCount);
        Assert.Contains(logs, static line => line.Contains("bridge error", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Open_failure_is_logged_and_does_not_block_later_devices()
    {
        var secondInner = new TestHidTransport();
        var factory = new TestDriverFactory();
        var device2 = TargetDevice with { Path = @"\\?\hid#vid_0001&pid_0000#test2" };
        var logs = new List<string>();
        var discovery = new DeviceDiscovery(
            new IUpsDriverFactory[] { factory },
            new TestDeviceEnumerator(new[] { TargetDevice, device2 }),
            new TestTransportFactory(device => device.Path == TargetDevice.Path
                ? throw new UpsTransportException("busy")
                : secondInner),
            logs.Add);

        var sessions = await discovery.DiscoverAsync(CancellationToken.None);

        var session = Assert.Single(sessions);
        Assert.Same(device2, session.Device);
        Assert.Contains(logs, static line => line.Contains("busy", StringComparison.Ordinal));
        await session.DisposeAsync();
    }

    [Fact]
    public async Task Enumerator_failure_is_logged_and_returns_empty()
    {
        var logs = new List<string>();
        var discovery = new DeviceDiscovery(
            new IUpsDriverFactory[] { new TestDriverFactory() },
            new TestDeviceEnumerator(_ => throw new UpsTransportException("sysfs missing")),
            new TestTransportFactory(_ => new TestHidTransport()),
            logs.Add);

        var sessions = await discovery.DiscoverAsync(CancellationToken.None);

        Assert.Empty(sessions);
        Assert.Contains(logs, static line => line.Contains("sysfs missing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancellation_propagates_and_disposes_transport()
    {
        var inner = new TestHidTransport();
        using var cts = new CancellationTokenSource();
        var factory = new TestDriverFactory(probe: (_, _) =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var discovery = new DeviceDiscovery(
            new IUpsDriverFactory[] { factory },
            new TestDeviceEnumerator(new[] { TargetDevice }),
            new TestTransportFactory(_ => inner));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await discovery.DiscoverAsync(cts.Token));
        Assert.Equal(1, inner.DisposeCount);
    }
}
