using Mecmon.Api;
using Mecmon.Core;
using Mecmon.Daemon;
using Mecmon.Ui;

namespace Mecmon.Ui.Desktop;

internal sealed class InProcessUpsClient : IUpsClient
{
    private readonly DaemonHost _host;

    public InProcessUpsClient(DaemonHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    public Task<UiStatus> GetStatusAsync(CancellationToken ct = default)
    {
        return Task.FromResult(MapStatus(_host.GetStatus()));
    }

    public Task<MecmonConfig> GetConfigAsync(CancellationToken ct = default)
    {
        return Task.FromResult(_host.GetConfig());
    }

    public async Task<MecmonConfig> SaveConfigAsync(MecmonConfig config, CancellationToken ct = default)
    {
        try
        {
            return await _host.UpdateConfigAsync(config, ct).ConfigureAwait(false);
        }
        catch (ConfigValidationException ex)
        {
            throw new UiApiException(ex.Message, ex);
        }
        catch (ConfigLoadException ex)
        {
            throw new UiApiException(ex.Message, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UiApiException(FormattableString.Invariant($"Cannot save configuration: {ex.Message}"), ex);
        }
    }

    public async Task<UiCommandResponse> SendCommandAsync(
        string id,
        int? minutes,
        CancellationToken ct = default)
    {
        if (!ApiCommandCatalog.TryResolve(id, minutes, out var resolved, out var error))
        {
            throw new UiApiException(error ?? "Unknown command.");
        }

        try
        {
            var response = await _host.ExecuteCommandAsync(resolved!, ct).ConfigureAwait(false);
            return new UiCommandResponse(response.Id, response.Status, response.Reason);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            throw new UiApiException(ex.Message, ex);
        }
    }

    public async Task<UiHistoryResponse> GetHistoryAsync(
        DateTimeOffset fromTime,
        DateTimeOffset toTime,
        TimeSpan stepInterval,
        CancellationToken ct = default)
    {
        var response = await _host.QueryHistoryAsync(fromTime, toTime, stepInterval, ct).ConfigureAwait(false);
        var samples = new UiHistorySample[response.Samples.Length];
        for (var i = 0; i < response.Samples.Length; i++)
        {
            samples[i] = MapSample(response.Samples[i]);
        }

        return new UiHistoryResponse(response.From, response.To, response.StepSeconds, samples);
    }

    public async Task<UiEventPage> GetEventsAsync(UiEventQuery query, CancellationToken ct = default)
    {
        var response = await _host.QueryEventsAsync(
            query.From,
            query.To,
            query.Search,
            query.Severity,
            query.Module,
            query.SortBy,
            query.Descending,
            query.Offset,
            query.Limit,
            ct).ConfigureAwait(false);
        var events = new UiHistoryEvent[response.Events.Length];
        for (var i = 0; i < response.Events.Length; i++)
        {
            var item = response.Events[i];
            events[i] = new UiHistoryEvent(item.Id, item.Timestamp, item.Kind, item.Detail);
        }

        return new UiEventPage(events, response.Total, response.Offset, response.Limit, response.HasMore);
    }

    public async Task<UiHistoryStats> GetHistoryStatsAsync(CancellationToken ct = default)
    {
        var stats = await _host.GetHistoryStatsAsync(ct).ConfigureAwait(false);
        return new UiHistoryStats(
            stats.Enabled,
            stats.SampleIntervalSeconds,
            stats.BytesPerRow,
            stats.MaxDays,
            stats.MaxSizeMb,
            stats.ConfiguredRetentionDays,
            stats.EffectiveRetentionDays,
            stats.CurrentSizeBytes,
            stats.SampleCount,
            stats.OldestSample,
            stats.NewestSample,
            stats.EventCount);
    }

    public async Task<UiTestNotificationResponse> SendTestNotificationAsync(
        string? channel,
        CancellationToken ct = default)
    {
        var response = await _host.SendTestNotificationAsync(channel, ct).ConfigureAwait(false);
        var results = new UiNotificationChannelResult[response.Results.Length];
        for (var i = 0; i < response.Results.Length; i++)
        {
            var item = response.Results[i];
            results[i] = new UiNotificationChannelResult(item.Channel, item.Success, item.Error);
        }

        return new UiTestNotificationResponse(response.Ok, response.Error, results);
    }

    public async IAsyncEnumerable<UiEvent> SubscribeEventsAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        using var subscription = _host.SubscribeEvents();
        while (!ct.IsCancellationRequested)
        {
            bool hasData;
            try
            {
                hasData = await subscription.Reader.WaitToReadAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                yield break;
            }

            if (!hasData)
            {
                yield break;
            }

            while (subscription.Reader.TryRead(out var apiEvent))
            {
                yield return new UiEvent(
                    apiEvent.Timestamp,
                    apiEvent.Kind,
                    apiEvent.Detail,
                    apiEvent.DurationSeconds);
            }
        }
    }

    private static UiStatus MapStatus(ApiStatusResponse status)
    {
        return new UiStatus(
            status.Timestamp,
            status.Connected,
            status.Device is { } device
                ? new UiDeviceInfo(
                    device.Path,
                    device.DriverId,
                    device.DriverDisplayName,
                    new UiDeviceIdentity(
                        device.Identity.Model,
                        device.Identity.Firmware,
                        device.Identity.Serial,
                        device.Identity.Manufacturer))
                : null,
            status.Sample is { } sample
                ? new UiSnapshot(
                    sample.Timestamp,
                    sample.InputVoltage,
                    sample.InputFaultVoltage,
                    sample.OutputVoltage,
                    sample.LoadPercent,
                    sample.FrequencyHz,
                    sample.BatteryVoltage,
                    sample.TemperatureC,
                    MapFlags(sample.Flags),
                    sample.StatusTokens)
                : null,
            status.Stale,
            status.LastError,
            new UiPolicyStatus(
                status.Policy.State,
                status.Policy.StateSince,
                status.Policy.OutageStartedAt,
                status.Policy.ShutdownDeadline,
                status.Policy.ShutdownScheduledAt,
                status.Policy.ShutdownCommitted));
    }

    private static UiHistorySample MapSample(ApiHistorySample sample)
    {
        return new UiHistorySample(
            sample.Timestamp,
            sample.InputVoltage,
            sample.InputFaultVoltage,
            sample.OutputVoltage,
            sample.LoadPercent,
            sample.FrequencyHz,
            sample.BatteryVoltage,
            sample.TemperatureC,
            MapFlags(sample.Flags),
            sample.SampleCount);
    }

    private static UiFlags MapFlags(ApiFlags flags)
    {
        return new UiFlags(
            flags.OnBattery,
            flags.BatteryLow,
            flags.AvrActive,
            flags.Fault,
            flags.LineInteractive,
            flags.SelfTest,
            flags.ShutdownActive,
            flags.BeeperEnabled);
    }
}
