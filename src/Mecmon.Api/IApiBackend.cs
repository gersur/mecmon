using System.Net;
using System.Threading.Channels;
using Mecmon.Core;
using Mecmon.Storage;

namespace Mecmon.Api;

public sealed record ApiResolvedCommand(string Id, UpsCommand? Command, bool ShutdownOsAndUps);

public static class ApiCommandCatalog
{
    public static bool TryResolve(
        string? id,
        int? minutes,
        out ApiResolvedCommand? command,
        out string? error)
    {
        command = null;
        error = null;

        if (string.IsNullOrWhiteSpace(id))
        {
            error = "Command id is required.";
            return false;
        }

        var normalized = id.Trim();
        switch (normalized)
        {
            case "battery_test_10s":
                command = new ApiResolvedCommand(normalized, UpsCommand.BatteryTestQuick, false);
                return true;

            case "battery_low_voltage_test":
                command = new ApiResolvedCommand(normalized, UpsCommand.BatteryTestDeep, false);
                return true;

            case "switch_buzzer":
                command = new ApiResolvedCommand(normalized, UpsCommand.ToggleBeeper, false);
                return true;

            case "cancel_test":
                command = new ApiResolvedCommand(normalized, UpsCommand.CancelTest, false);
                return true;

            case "cancel_shutdown":
                command = new ApiResolvedCommand(normalized, UpsCommand.CancelOutputOff, false);
                return true;

            case "battery_test_minutes":
                if (minutes is null)
                {
                    error = "Command 'battery_test_minutes' requires minutes.";
                    return false;
                }

                if (minutes is < 1 or > 99)
                {
                    error = "Command 'battery_test_minutes' minutes must be between 1 and 99.";
                    return false;
                }

                command = new ApiResolvedCommand(
                    normalized,
                    UpsCommand.TimedBatteryTest(minutes.Value),
                    false);
                return true;

            case "shutdown_os_and_ups":
                command = new ApiResolvedCommand(normalized, null, true);
                return true;

            default:
                error = FormattableString.Invariant($"Unknown command id '{normalized}'.");
                return false;
        }
    }
}

public interface IApiEventSubscription : IDisposable
{
    ChannelReader<ApiEvent> Reader { get; }
}

public sealed class ApiEventHub
{
    private readonly object _gate = new();
    private readonly List<Channel<ApiEvent>> _subscribers = [];

    public IApiEventSubscription Subscribe()
    {
        var channel = Channel.CreateBounded<ApiEvent>(new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

        lock (_gate)
        {
            _subscribers.Add(channel);
        }

        return new Subscription(this, channel);
    }

    public void Publish(ApiEvent apiEvent)
    {
        ArgumentNullException.ThrowIfNull(apiEvent);
        List<Channel<ApiEvent>> subscribers;
        lock (_gate)
        {
            subscribers = [.. _subscribers];
        }

        for (var i = 0; i < subscribers.Count; i++)
        {
            _ = subscribers[i].Writer.TryWrite(apiEvent);
        }
    }

    private void Unsubscribe(Channel<ApiEvent> channel)
    {
        lock (_gate)
        {
            _ = _subscribers.Remove(channel);
        }

        _ = channel.Writer.TryComplete();
    }

    private sealed class Subscription : IApiEventSubscription
    {
        private readonly ApiEventHub _hub;
        private readonly Channel<ApiEvent> _channel;
        private bool _disposed;

        public Subscription(ApiEventHub hub, Channel<ApiEvent> channel)
        {
            _hub = hub;
            _channel = channel;
        }

        public ChannelReader<ApiEvent> Reader => _channel.Reader;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _hub.Unsubscribe(_channel);
        }
    }
}

public interface IApiBackend
{
    ApiStatusResponse GetStatus();

    MecmonConfig GetConfig();

    Task<MecmonConfig> UpdateConfigAsync(MecmonConfig config, CancellationToken ct);

    Task<ApiHistoryResponse> QueryHistoryAsync(
        DateTimeOffset fromTime,
        DateTimeOffset toTime,
        TimeSpan? stepInterval,
        CancellationToken ct);

    Task<ApiHistoryEventsResponse> QueryEventsAsync(
        DateTimeOffset fromTime,
        DateTimeOffset toTime,
        string? search,
        string? severity,
        string? moduleFilter,
        string sortBy,
        bool descending,
        int offset,
        int limit,
        CancellationToken ct);

    Task<ApiHistoryStatsResponse> GetHistoryStatsAsync(CancellationToken ct);

    Task<ApiCommandResponse> ExecuteCommandAsync(ApiResolvedCommand command, CancellationToken ct);

    Task<ApiTestNotificationResponse> SendTestNotificationAsync(string? channel, CancellationToken ct);

    IApiEventSubscription SubscribeEvents();

    Task RecordApiAuditAsync(string kind, string detail, CancellationToken ct = default);
}

public sealed record ApiServerOptions(
    IPEndPoint? HttpEndpoint,
    string? UnixSocketPath,
    string? Token,
    string? StaticWebRoot = null);

public static class HistoryAggregation
{
    public static ApiHistorySample[] Aggregate(
        IReadOnlyList<HistorySample> samples,
        TimeSpan? step)
    {
        ArgumentNullException.ThrowIfNull(samples);

        if (step is null)
        {
            var raw = new ApiHistorySample[samples.Count];
            for (var i = 0; i < samples.Count; i++)
            {
                raw[i] = ApiMapping.ToHistorySample(samples[i]);
            }

            return raw;
        }

        var stepSeconds = (long)Math.Max(1, Math.Round(step.Value.TotalSeconds, MidpointRounding.AwayFromZero));
        var buckets = new List<Bucket>();
        long? currentBucket = null;
        Bucket? bucket = null;

        for (var i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            var unix = sample.Timestamp.ToUnixTimeSeconds();
            var bucketStart = unix >= 0
                ? unix - (unix % stepSeconds)
                : unix - (((unix % stepSeconds) + stepSeconds) % stepSeconds);

            if (currentBucket != bucketStart || bucket is null)
            {
                if (bucket is not null)
                {
                    buckets.Add(bucket);
                }

                currentBucket = bucketStart;
                bucket = new Bucket(bucketStart);
            }

            bucket.Add(sample);
        }

        if (bucket is not null)
        {
            buckets.Add(bucket);
        }

        var result = new ApiHistorySample[buckets.Count];
        for (var i = 0; i < buckets.Count; i++)
        {
            result[i] = buckets[i].Build();
        }

        return result;
    }

    private sealed class Bucket
    {
        private readonly long _bucketStart;
        private int _count;
        private double _inSum;
        private int _inCount;
        private double _faultSum;
        private int _faultCount;
        private double _outSum;
        private int _outCount;
        private double _loadSum;
        private int _loadCount;
        private double _freqSum;
        private int _freqCount;
        private double _battSum;
        private int _battCount;
        private double _tempSum;
        private int _tempCount;
        private UpsFlags _flags;

        public Bucket(long bucketStart)
        {
            _bucketStart = bucketStart;
        }

        public void Add(HistorySample sample)
        {
            _count++;
            _flags |= sample.Flags;
            Add(sample.InputVoltage, ref _inSum, ref _inCount);
            Add(sample.InputFaultVoltage, ref _faultSum, ref _faultCount);
            Add(sample.OutputVoltage, ref _outSum, ref _outCount);
            if (sample.LoadPercent is { } load)
            {
                _loadSum += load;
                _loadCount++;
            }

            Add(sample.FrequencyHz, ref _freqSum, ref _freqCount);
            Add(sample.BatteryVoltage, ref _battSum, ref _battCount);
            Add(sample.TemperatureC, ref _tempSum, ref _tempCount);
        }

        public ApiHistorySample Build()
        {
            return new ApiHistorySample(
                DateTimeOffset.FromUnixTimeSeconds(_bucketStart),
                Average(_inSum, _inCount),
                Average(_faultSum, _faultCount),
                Average(_outSum, _outCount),
                _loadCount == 0 ? null : (int)Math.Round(_loadSum / _loadCount, MidpointRounding.AwayFromZero),
                Average(_freqSum, _freqCount),
                Average(_battSum, _battCount),
                Average(_tempSum, _tempCount),
                ApiFlags.From(_flags),
                _count);
        }

        private static void Add(double? value, ref double sum, ref int count)
        {
            if (value is { } number)
            {
                sum += number;
                count++;
            }
        }

        private static double? Average(double sum, int count)
        {
            return count == 0 ? null : sum / count;
        }
    }
}
