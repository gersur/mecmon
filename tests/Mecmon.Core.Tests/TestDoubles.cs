using Mecmon.Core;

namespace Mecmon.Core.Tests;

internal sealed class TestHidTransport : IHidTransport
{
    private readonly Func<ushort, ushort, CancellationToken, ValueTask<byte[]>> _handler;

    public TestHidTransport(Func<ushort, ushort, CancellationToken, ValueTask<byte[]>>? handler = null)
    {
        _handler = handler ?? ((_, _, _) => ValueTask.FromResult(UsbStringDescriptor.Encode("UPS No Ack")));
        Device = new DeviceDescriptor(
            @"\\?\hid#vid_0001&pid_0000#test",
            0x0001,
            0x0000,
            "MEC0003",
            null,
            TransportKind.Hid);
    }

    public DeviceDescriptor Device { get; }

    public List<(ushort Index, ushort WireLength)> Requests { get; } = [];

    public int DisposeCount { get; private set; }

    public ValueTask<byte[]> GetStringDescriptorAsync(ushort index, ushort wireLength, CancellationToken ct)
    {
        Requests.Add((index, wireLength));
        return _handler(index, wireLength, ct);
    }

    public ValueTask<byte[]> GetFeatureReportAsync(byte reportId, int length, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    public ValueTask SetFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    public ValueTask<byte[]> ReadInputReportAsync(byte reportId, int length, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        return ValueTask.CompletedTask;
    }
}

internal sealed class TestSerialTransport : ISerialTransport
{
    public DeviceDescriptor Device { get; } = new(
        "serial",
        0x0001,
        0x0000,
        "MEC0003",
        null,
        TransportKind.Serial);

    public List<byte[]> Writes { get; } = [];

    public int DisposeCount { get; private set; }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        Writes.Add(data.ToArray());
        return ValueTask.CompletedTask;
    }

    public ValueTask<byte[]> ReadUntilAsync(byte terminator, TimeSpan timeout, CancellationToken ct)
    {
        return ValueTask.FromResult(new[] { terminator });
    }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        return ValueTask.CompletedTask;
    }
}

internal sealed class TestDriver : IUpsDriver
{
    private readonly Func<CancellationToken, ValueTask<UpsSnapshot>> _read;
    private readonly IUpsTransport? _ownedTransport;
    private bool _disposed;

    public TestDriver(Func<CancellationToken, ValueTask<UpsSnapshot>>? read = null, IUpsTransport? ownedTransport = null)
    {
        _read = read ?? (_ => ValueTask.FromResult(CreateSnapshot()));
        _ownedTransport = ownedTransport;
    }

    public UpsIdentity Identity => UpsIdentity.Unknown;

    public UpsCapabilities Capabilities { get; } = new(
        new HashSet<UpsMeasurement>(),
        new HashSet<UpsCommand>(),
        Array.Empty<DelayOption>(),
        false);

    public int DisposeCount { get; private set; }

    public ValueTask<UpsSnapshot> ReadStatusAsync(CancellationToken ct)
    {
        return _read(ct);
    }

    public ValueTask<CommandResult> ExecuteAsync(UpsCommand command, CancellationToken ct)
    {
        return ValueTask.FromResult(CommandResult.NotSupported);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        DisposeCount++;
        return _ownedTransport is null ? ValueTask.CompletedTask : _ownedTransport.DisposeAsync();
    }

    public static UpsSnapshot CreateSnapshot(DateTimeOffset? timestamp = null)
    {
        return new UpsSnapshot(
            timestamp ?? TimeProvider.System.GetUtcNow(),
            237.0,
            0.0,
            237.0,
            37,
            50.0,
            13.4,
            29.0,
            null,
            null,
            UpsFlags.None,
            UpsStatusTokens.Derive(UpsFlags.None, 237.0, 237.0));
    }
}

internal sealed class TestDriverFactory : IUpsDriverFactory
{
    private readonly Func<DeviceDescriptor, bool> _matches;
    private readonly Func<IUpsTransport, CancellationToken, ValueTask<ProbeResult>> _probe;
    private readonly Func<DeviceDescriptor, IUpsTransport, IUpsDriver> _create;

    public TestDriverFactory(
        string driverId = "test",
        Func<DeviceDescriptor, bool>? matches = null,
        Func<IUpsTransport, CancellationToken, ValueTask<ProbeResult>>? probe = null,
        Func<DeviceDescriptor, IUpsTransport, IUpsDriver>? create = null,
        DriverPacing? pacing = null)
    {
        DriverId = driverId;
        Info = new DriverInfo(
            "Test driver",
            "test",
            new Uri("https://example.com/test", UriKind.Absolute),
            pacing ?? new DriverPacing(TimeSpan.Zero, 1));
        _matches = matches ?? (static _ => true);
        _probe = probe ?? (static (_, _) => ValueTask.FromResult(ProbeResult.Match));
        _create = create ?? (static (_, transport) => new TestDriver(ownedTransport: transport));
    }

    public string DriverId { get; }

    public DriverInfo Info { get; }

    public List<IUpsTransport> ProbedTransports { get; } = [];

    public List<IUpsTransport> CreatedTransports { get; } = [];

    public bool Matches(DeviceDescriptor device)
    {
        return _matches(device);
    }

    public ValueTask<ProbeResult> ProbeAsync(IUpsTransport transport, CancellationToken ct)
    {
        ProbedTransports.Add(transport);
        return _probe(transport, ct);
    }

    public IUpsDriver Create(DeviceDescriptor device, IUpsTransport transport, DriverOptions options)
    {
        CreatedTransports.Add(transport);
        return _create(device, transport);
    }
}

internal sealed class TestTransportFactory : ITransportFactory
{
    private readonly Func<DeviceDescriptor, IUpsTransport> _open;

    public TestTransportFactory(Func<DeviceDescriptor, IUpsTransport> open)
    {
        _open = open;
    }

    public List<DeviceDescriptor> OpenedDevices { get; } = [];

    public IUpsTransport Open(DeviceDescriptor device)
    {
        OpenedDevices.Add(device);
        return _open(device);
    }
}

internal sealed class TestDeviceEnumerator : IDeviceEnumerator
{
    private readonly Func<CancellationToken, ValueTask<IReadOnlyList<DeviceDescriptor>>> _enumerate;

    public TestDeviceEnumerator(IReadOnlyList<DeviceDescriptor> devices)
        : this(_ => ValueTask.FromResult(devices))
    {
    }

    public TestDeviceEnumerator(Func<CancellationToken, ValueTask<IReadOnlyList<DeviceDescriptor>>> enumerate)
    {
        _enumerate = enumerate;
    }

    public ValueTask<IReadOnlyList<DeviceDescriptor>> EnumerateAsync(CancellationToken ct)
    {
        return _enumerate(ct);
    }
}
