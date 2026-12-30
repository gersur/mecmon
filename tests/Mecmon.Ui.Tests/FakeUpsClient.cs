using System.Runtime.CompilerServices;
using Mecmon.Core;
using Mecmon.Ui;

namespace Mecmon.Ui.Tests;

internal sealed class FakeUpsClient : IUpsClient
{
    public UiStatus Status { get; set; } = CreateStatus(UpsFlags.None, "onMains", null);

    public MecmonConfig Config { get; set; } = new();

    public MecmonConfig? SavedConfig { get; private set; }

    public List<(string Id, int? Minutes)> Commands { get; } = [];

    public UiCommandResponse CommandResponse { get; set; } = new("", "ok", null);

    public UiHistoryResponse History { get; set; } = new(
        DateTimeOffset.UnixEpoch,
        DateTimeOffset.UnixEpoch,
        300,
        []);

    public UiHistoryEvent[] RecentEvents { get; set; } = [];

    public UiHistoryStats Stats { get; set; } = new(
        true,
        2,
        29.3,
        41.5,
        50,
        null,
        41.5,
        1024,
        10,
        DateTimeOffset.UnixEpoch,
        DateTimeOffset.UnixEpoch.AddHours(1),
        2);

    public UiTestNotificationResponse NotificationResponse { get; set; } = new(true, null, []);

    public string? LastTestChannel { get; private set; }

    public Task<UiStatus> GetStatusAsync(CancellationToken ct = default)
    {
        return Task.FromResult(Status);
    }

    public Task<MecmonConfig> GetConfigAsync(CancellationToken ct = default)
    {
        return Task.FromResult(Config);
    }

    public Task<MecmonConfig> SaveConfigAsync(MecmonConfig config, CancellationToken ct = default)
    {
        Config = config;
        SavedConfig = config;
        return Task.FromResult(config);
    }

    public Task<UiCommandResponse> SendCommandAsync(string id, int? minutes, CancellationToken ct = default)
    {
        Commands.Add((id, minutes));
        return Task.FromResult(CommandResponse with { Id = id });
    }

    public Task<UiHistoryResponse> GetHistoryAsync(
        DateTimeOffset fromTime,
        DateTimeOffset toTime,
        TimeSpan stepInterval,
        CancellationToken ct = default)
    {
        return Task.FromResult(History);
    }

    public Task<UiEventPage> GetEventsAsync(UiEventQuery query, CancellationToken ct = default)
    {
        IEnumerable<UiHistoryEvent> filtered = RecentEvents;
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            filtered = filtered.Where(item =>
                UiText.EventDescription(new UiEvent(item.Timestamp, item.Kind, item.Detail, null))
                    .Contains(term, StringComparison.OrdinalIgnoreCase) ||
                UiText.EventModule(item.Kind).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                UiText.EventSeverity(item.Kind).Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query.Severity))
        {
            filtered = filtered.Where(item => string.Equals(UiText.EventSeverity(item.Kind), query.Severity, StringComparison.Ordinal));
        }

        if (!string.IsNullOrWhiteSpace(query.Module))
        {
            filtered = filtered.Where(item => string.Equals(UiText.EventModule(item.Kind), query.Module, StringComparison.Ordinal));
        }

        var ordered = query.SortBy switch
        {
            "Severity" => query.Descending
                ? filtered.OrderByDescending(item => UiText.EventSeverity(item.Kind), StringComparer.Ordinal)
                : filtered.OrderBy(item => UiText.EventSeverity(item.Kind), StringComparer.Ordinal),
            "Module" => query.Descending
                ? filtered.OrderByDescending(item => UiText.EventModule(item.Kind), StringComparer.Ordinal)
                : filtered.OrderBy(item => UiText.EventModule(item.Kind), StringComparer.Ordinal),
            "Description" => query.Descending
                ? filtered.OrderByDescending(item => UiText.EventDescription(new UiEvent(item.Timestamp, item.Kind, item.Detail, null)), StringComparer.Ordinal)
                : filtered.OrderBy(item => UiText.EventDescription(new UiEvent(item.Timestamp, item.Kind, item.Detail, null)), StringComparer.Ordinal),
            _ => query.Descending
                ? filtered.OrderByDescending(item => item.Timestamp)
                : filtered.OrderBy(item => item.Timestamp),
        };
        var all = ordered.ToArray();
        var page = all.Skip(query.Offset).Take(query.Limit).ToArray();
        return Task.FromResult(new UiEventPage(
            page,
            all.Length,
            query.Offset,
            query.Limit,
            query.Offset + page.Length < all.Length));
    }

    public Task<UiHistoryStats> GetHistoryStatsAsync(CancellationToken ct = default)
    {
        return Task.FromResult(Stats);
    }

    public Task<UiTestNotificationResponse> SendTestNotificationAsync(string? channel, CancellationToken ct = default)
    {
        LastTestChannel = channel;
        return Task.FromResult(NotificationResponse);
    }

    public async IAsyncEnumerable<UiEvent> SubscribeEventsAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }

    public static UiStatus CreateStatus(
        UpsFlags flags,
        string policyState,
        DateTimeOffset? deadline)
    {
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        return new UiStatus(
            timestamp,
            true,
            new UiDeviceInfo(
                "fake://mec0003",
                "mec0003",
                "MEC0003",
                new UiDeviceIdentity(null, "V3.8", null, null)),
            new UiSnapshot(
                timestamp,
                237.0,
                0.0,
                237.0,
                37,
                50.0,
                13.4,
                29.0,
                new UiFlags(
                    flags.HasFlag(UpsFlags.OnBattery),
                    flags.HasFlag(UpsFlags.BatteryLow),
                    flags.HasFlag(UpsFlags.AvrActive),
                    flags.HasFlag(UpsFlags.Fault),
                    flags.HasFlag(UpsFlags.LineInteractive),
                    flags.HasFlag(UpsFlags.SelfTest),
                    flags.HasFlag(UpsFlags.ShutdownActive),
                    flags.HasFlag(UpsFlags.BeeperEnabled)),
                ["OL"]),
            false,
            null,
            new UiPolicyStatus(
                policyState,
                timestamp,
                policyState == "onMains" ? null : timestamp,
                deadline,
                null,
                false));
    }
}
