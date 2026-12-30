using System.Diagnostics.CodeAnalysis;
using Mecmon.Core;

namespace Mecmon.Storage;

public sealed class HistoryWriter : IAsyncDisposable
{
    private readonly HistoryStore _store;
    private readonly HistoryOptions _options;
    private readonly TimeSpan _sampleInterval;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string>? _log;
    private readonly object _gate = new();
    private readonly List<UpsSnapshot> _samples = [];
    private readonly List<HistoryEventEntry> _events = [];
    private bool _disposed;

    public HistoryWriter(
        HistoryStore store,
        HistoryOptions options,
        TimeSpan sampleInterval,
        TimeProvider? timeProvider = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _store = store;
        _options = options;
        _sampleInterval = sampleInterval;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _log = log;

        var forecast = HistoryForecast.Compute(sampleInterval, options);
        if (options.RetentionDays is { } requested && requested > forecast.MaxDays)
        {
            _log?.Invoke(FormattableString.Invariant(
                $"history.retentionDays={requested} clamped to {forecast.MaxDays:F1} days at {options.MaxSizeMb} MiB."));
        }
    }

    public HistoryOptions Options => _options;

    public void Enqueue(UpsSnapshot snapshot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!_options.Enabled)
        {
            return;
        }

        lock (_gate)
        {
            _samples.Add(snapshot);
        }
    }

    public void EnqueueEvent(string kind, string? detail = null, DateTimeOffset? timestamp = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        if (!_options.Enabled)
        {
            return;
        }

        lock (_gate)
        {
            _events.Add(new HistoryEventEntry(timestamp ?? _timeProvider.GetUtcNow(), kind, detail));
        }
    }

    public async Task<bool> FlushAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_options.Enabled)
        {
            return false;
        }

        List<UpsSnapshot> samples;
        List<HistoryEventEntry> events;
        lock (_gate)
        {
            if (_samples.Count == 0 && _events.Count == 0)
            {
                return false;
            }

            samples = [.. _samples];
            events = [.. _events];
            _samples.Clear();
            _events.Clear();
        }

        await _store.InsertBatchAsync(samples, events, ct).ConfigureAwait(false);
        _ = await _store.EnforceRetentionAsync(_options, _sampleInterval, ct).ConfigureAwait(false);
        return true;
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A failed history commit is logged and the writer keeps running.")]
    public async Task RunAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var interval = TimeSpan.FromSeconds(_options.BatchCommitSeconds);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, _timeProvider, ct).ConfigureAwait(false);
                _ = await FlushAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log?.Invoke(FormattableString.Invariant($"history commit failed: {ex.Message}"));
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        List<UpsSnapshot> samples;
        List<HistoryEventEntry> events;
        lock (_gate)
        {
            samples = [.. _samples];
            events = [.. _events];
            _samples.Clear();
            _events.Clear();
        }

        if (_options.Enabled && (samples.Count > 0 || events.Count > 0))
        {
            await _store.InsertBatchAsync(samples, events, CancellationToken.None).ConfigureAwait(false);
            _ = await _store.EnforceRetentionAsync(_options, _sampleInterval, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
