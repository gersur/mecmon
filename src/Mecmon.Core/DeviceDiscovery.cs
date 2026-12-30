using System.ComponentModel;
using Mecmon.Core;

namespace Mecmon.Core;

public sealed record DeviceSession(DeviceDescriptor Device, IUpsDriverFactory Factory, IUpsDriver Driver) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        return Driver.DisposeAsync();
    }
}

public sealed class DeviceDiscovery
{
    private readonly IReadOnlyList<IUpsDriverFactory> _factories;
    private readonly IDeviceEnumerator _enumerator;
    private readonly ITransportFactory _transportFactory;
    private readonly Action<string>? _log;

    public DeviceDiscovery(
        IReadOnlyList<IUpsDriverFactory> factories,
        IDeviceEnumerator enumerator,
        ITransportFactory transportFactory,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(factories);
        ArgumentNullException.ThrowIfNull(enumerator);
        ArgumentNullException.ThrowIfNull(transportFactory);
        _factories = factories;
        _enumerator = enumerator;
        _transportFactory = transportFactory;
        _log = log;
    }

    public async ValueTask<IReadOnlyList<DeviceSession>> DiscoverAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<DeviceDescriptor> devices;
        try
        {
            devices = await _enumerator.EnumerateAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is UpsTransportException or UnauthorizedAccessException or IOException or Win32Exception)
        {
            _log?.Invoke(FormattableString.Invariant($"Device enumeration failed: {ex.Message}"));
            return [];
        }

        var sessions = new List<DeviceSession>(devices.Count);
        foreach (var device in devices)
        {
            ct.ThrowIfCancellationRequested();
            var matching = _factories.Where(factory => factory.Matches(device)).ToList();
            if (matching.Count == 0)
            {
                _log?.Invoke(FormattableString.Invariant(
                    $"No driver matched device {device.VendorId:X4}:{device.ProductId:X4} at {device.Path}."));
                continue;
            }

            foreach (var factory in matching)
            {
                ct.ThrowIfCancellationRequested();
                IUpsTransport? rawTransport = null;
                IUpsTransport? pacedTransport = null;
                try
                {
                    rawTransport = _transportFactory.Open(device);
                    pacedTransport = PacedTransport.Wrap(rawTransport, factory.Info.Pacing);
                    rawTransport = null;

                    var probe = await factory.ProbeAsync(pacedTransport, ct).ConfigureAwait(false);
                    if (!probe.Matched)
                    {
                        _log?.Invoke(FormattableString.Invariant(
                            $"Driver '{factory.DriverId}' did not match {device.Path}: {probe.Reason}"));
                        continue;
                    }

                    var driver = factory.Create(device, pacedTransport, DriverOptions.Default);
                    pacedTransport = null;
                    sessions.Add(new DeviceSession(device, factory, driver));
                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is UpsTransportException or UpsProtocolException or NotSupportedException or IOException or UnauthorizedAccessException or Win32Exception)
                {
                    _log?.Invoke(FormattableString.Invariant(
                        $"Device {device.Path} failed during discovery: {ex.Message}"));
                    break;
                }
                finally
                {
                    if (pacedTransport is not null)
                    {
                        await pacedTransport.DisposeAsync().ConfigureAwait(false);
                    }
                    else if (rawTransport is not null)
                    {
                        await rawTransport.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
        }

        return sessions;
    }
}
