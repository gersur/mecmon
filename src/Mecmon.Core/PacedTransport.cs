namespace Mecmon.Core;

public static class PacedTransport
{
    public static IUpsTransport Wrap(IUpsTransport inner, DriverPacing pacing, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(pacing);

        var clock = timeProvider ?? TimeProvider.System;
        return inner switch
        {
            IHidTransport hid => new PacedHidTransport(hid, pacing, clock),
            ISerialTransport serial => new PacedSerialTransport(serial, pacing, clock),
            _ => throw new NotSupportedException("Transport does not support pacing."),
        };
    }
}

internal sealed class TransportPacer : IDisposable
{
    private readonly SemaphoreSlim _slots;
    private readonly SemaphoreSlim _scheduleGate = new(1, 1);
    private readonly TimeSpan _minInterval;
    private readonly TimeProvider _timeProvider;
    private long _lastStartTimestamp;
    private bool _hasStarted;
    private bool _disposed;

    public TransportPacer(DriverPacing pacing, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(pacing);
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (pacing.MinInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pacing), "Minimum interval must not be negative.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(pacing.MaxInFlight, 1);

        _minInterval = pacing.MinInterval;
        _timeProvider = timeProvider;
        _slots = new SemaphoreSlim(pacing.MaxInFlight, pacing.MaxInFlight);
    }

    public async ValueTask<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, ValueTask<TResult>> operation,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _slots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WaitForIntervalAsync(ct).ConfigureAwait(false);
            return await operation(ct).ConfigureAwait(false);
        }
        finally
        {
            _slots.Release();
        }
    }

    public async ValueTask ExecuteAsync(Func<CancellationToken, ValueTask> operation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _slots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WaitForIntervalAsync(ct).ConfigureAwait(false);
            await operation(ct).ConfigureAwait(false);
        }
        finally
        {
            _slots.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _slots.Dispose();
        _scheduleGate.Dispose();
    }

    private async ValueTask WaitForIntervalAsync(CancellationToken ct)
    {
        await _scheduleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_hasStarted)
            {
                var elapsed = _timeProvider.GetElapsedTime(_lastStartTimestamp);
                if (elapsed < _minInterval)
                {
                    await Task.Delay(_minInterval - elapsed, _timeProvider, ct).ConfigureAwait(false);
                }
            }

            _lastStartTimestamp = _timeProvider.GetTimestamp();
            _hasStarted = true;
        }
        finally
        {
            _scheduleGate.Release();
        }
    }
}

internal sealed class PacedHidTransport : IHidTransport
{
    private readonly IHidTransport _inner;
    private readonly TransportPacer _pacer;
    private bool _disposed;

    public PacedHidTransport(IHidTransport inner, DriverPacing pacing, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _pacer = new TransportPacer(pacing, timeProvider);
    }

    public DeviceDescriptor Device => _inner.Device;

    public ValueTask<byte[]> GetStringDescriptorAsync(ushort index, ushort wireLength, CancellationToken ct)
    {
        return _pacer.ExecuteAsync(
            token => _inner.GetStringDescriptorAsync(index, wireLength, token),
            ct);
    }

    public ValueTask<byte[]> GetFeatureReportAsync(byte reportId, int length, CancellationToken ct)
    {
        return _pacer.ExecuteAsync(
            token => _inner.GetFeatureReportAsync(reportId, length, token),
            ct);
    }

    public ValueTask SetFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        return _pacer.ExecuteAsync(
            token => _inner.SetFeatureReportAsync(reportId, data, token),
            ct);
    }

    public ValueTask<byte[]> ReadInputReportAsync(byte reportId, int length, CancellationToken ct)
    {
        return _pacer.ExecuteAsync(
            token => _inner.ReadInputReportAsync(reportId, length, token),
            ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pacer.Dispose();
        await _inner.DisposeAsync().ConfigureAwait(false);
    }
}

internal sealed class PacedSerialTransport : ISerialTransport
{
    private readonly ISerialTransport _inner;
    private readonly TransportPacer _pacer;
    private bool _disposed;

    public PacedSerialTransport(ISerialTransport inner, DriverPacing pacing, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _pacer = new TransportPacer(pacing, timeProvider);
    }

    public DeviceDescriptor Device => _inner.Device;

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        return _pacer.ExecuteAsync(
            token => _inner.WriteAsync(data, token),
            ct);
    }

    public ValueTask<byte[]> ReadUntilAsync(byte terminator, TimeSpan timeout, CancellationToken ct)
    {
        return _pacer.ExecuteAsync(
            token => _inner.ReadUntilAsync(terminator, timeout, token),
            ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pacer.Dispose();
        await _inner.DisposeAsync().ConfigureAwait(false);
    }
}
