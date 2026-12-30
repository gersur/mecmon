namespace Mecmon.Core;

public interface IUpsDriver : IAsyncDisposable
{
    UpsIdentity Identity { get; }

    UpsCapabilities Capabilities { get; }

    ValueTask<UpsSnapshot> ReadStatusAsync(CancellationToken ct);

    ValueTask<CommandResult> ExecuteAsync(UpsCommand command, CancellationToken ct);
}

public interface IUpsDriverFactory
{
    string DriverId { get; }

    DriverInfo Info { get; }

    bool Matches(DeviceDescriptor device);

    ValueTask<ProbeResult> ProbeAsync(IUpsTransport transport, CancellationToken ct);

    IUpsDriver Create(DeviceDescriptor device, IUpsTransport transport, DriverOptions options);
}
