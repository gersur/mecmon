using System.Diagnostics.CodeAnalysis;

namespace Mecmon.Core;

public sealed record SamplerState(UpsSnapshot? Latest, bool IsStale, string? LastError)
{
    public bool HasSample => Latest is not null;
}

public sealed class UpsSampler
{
    private readonly IUpsDriver _driver;
    private readonly TimeSpan _interval;
    private readonly TimeProvider _timeProvider;
    private SamplerState _state = new(null, false, null);

    public UpsSampler(IUpsDriver driver, TimeSpan? interval = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(driver);
        var resolvedInterval = interval ?? DefaultInterval;
        if (resolvedInterval < MinimumInterval)
        {
            throw new ArgumentOutOfRangeException(
                nameof(interval),
                resolvedInterval,
                "Sample interval must be at least 1 second.");
        }

        _driver = driver;
        _interval = resolvedInterval;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public static TimeSpan DefaultInterval => TimeSpan.FromSeconds(2);

    public static TimeSpan MinimumInterval => TimeSpan.FromSeconds(1);

    public TimeSpan Interval => _interval;

    public SamplerState State => Volatile.Read(ref _state);

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A failed poll marks the sample stale and the loop keeps running.")]
    public async ValueTask<SamplerState> PollOnceAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            var snapshot = await _driver.ReadStatusAsync(ct).ConfigureAwait(false);
            var next = new SamplerState(snapshot, IsStale: false, LastError: null);
            Volatile.Write(ref _state, next);
            return next;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var next = new SamplerState(_state.Latest, IsStale: true, LastError: ex.Message);
            Volatile.Write(ref _state, next);
            return next;
        }
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                _ = await PollOnceAsync(ct).ConfigureAwait(false);
                await Task.Delay(_interval, _timeProvider, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
