using Mecmon.Api;
using Mecmon.Core;
using Mecmon.Storage;

namespace Mecmon.Api.Tests;

internal sealed class FakeApiBackend : IApiBackend
{
    public ApiEventHub Events { get; } = new();

    public MecmonConfig Config { get; set; } = new();

    public ApiStatusResponse Status { get; set; } = new(
        new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
        false,
        null,
        null,
        false,
        null,
        new ApiPolicyStatus(
            "onMains",
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            null,
            null,
            null,
            false));

    public ApiHistoryStatsResponse Stats { get; set; } = new(
        true,
        2,
        29.3,
        43200,
        1_265_760,
        41.5,
        50,
        null,
        41.5,
        1024,
        10,
        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
        2);

    public List<HistorySample> Samples { get; } = [];

    public List<ApiHistoryEvent> HistoryEvents { get; } = [];

    public List<ApiResolvedCommand> ReceivedCommands { get; } = [];

    public Func<ApiResolvedCommand, ApiCommandResponse>? CommandHandler { get; set; }

    public Func<string?, ApiTestNotificationResponse>? TestNotificationHandler { get; set; }

    public string? LastTestNotificationChannel { get; private set; }

    public DateTimeOffset? LastFrom { get; private set; }

    public DateTimeOffset? LastTo { get; private set; }

    public TimeSpan? LastStep { get; private set; }

    public ApiStatusResponse GetStatus()
    {
        return Status;
    }

    public MecmonConfig GetConfig()
    {
        return Config;
    }

    public Task<MecmonConfig> UpdateConfigAsync(MecmonConfig config, CancellationToken ct)
    {
        Config = config;
        return Task.FromResult(config);
    }

    public Task<ApiHistoryResponse> QueryHistoryAsync(
        DateTimeOffset fromTime,
        DateTimeOffset toTime,
        TimeSpan? stepInterval,
        CancellationToken ct)
    {
        LastFrom = fromTime;
        LastTo = toTime;
        LastStep = stepInterval;
        var aggregated = HistoryAggregation.Aggregate(Samples, stepInterval);
        return Task.FromResult(new ApiHistoryResponse(
            fromTime,
            toTime,
            stepInterval?.TotalSeconds,
            aggregated));
    }

    public Task<ApiHistoryEventsResponse> QueryEventsAsync(
        DateTimeOffset fromTime,
        DateTimeOffset toTime,
        string? search,
        string? severity,
        string? moduleFilter,
        string sortBy,
        bool descending,
        int offset,
        int limit,
        CancellationToken ct)
    {
        IEnumerable<ApiHistoryEvent> query = HistoryEvents;
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(item =>
                item.Kind.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (item.Detail?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        if (!string.IsNullOrWhiteSpace(severity))
        {
            query = query.Where(item => string.Equals(LogEventCatalog.Severity(item.Kind), severity, StringComparison.Ordinal));
        }

        if (!string.IsNullOrWhiteSpace(moduleFilter))
        {
            query = query.Where(item => string.Equals(LogEventCatalog.Module(item.Kind), moduleFilter, StringComparison.Ordinal));
        }

        var ordered = query.OrderBy(item => item.Timestamp).ThenBy(item => item.Id).ToArray();
        if (descending)
        {
            Array.Reverse(ordered);
        }

        var page = ordered.Skip(offset).Take(limit).ToArray();
        return Task.FromResult(new ApiHistoryEventsResponse(
            fromTime,
            toTime,
            ordered.Length,
            offset,
            limit,
            offset + page.Length < ordered.Length,
            page));
    }

    public Task<ApiHistoryStatsResponse> GetHistoryStatsAsync(CancellationToken ct)
    {
        return Task.FromResult(Stats);
    }

    public Task<ApiCommandResponse> ExecuteCommandAsync(ApiResolvedCommand command, CancellationToken ct)
    {
        ReceivedCommands.Add(command);
        var response = CommandHandler?.Invoke(command) ??
            new ApiCommandResponse(command.Id, "ok", null);
        return Task.FromResult(response);
    }

    public Task<ApiTestNotificationResponse> SendTestNotificationAsync(string? channel, CancellationToken ct)
    {
        LastTestNotificationChannel = channel;
        var response = TestNotificationHandler?.Invoke(channel) ?? new ApiTestNotificationResponse(true, null, []);
        return Task.FromResult(response);
    }

    public IApiEventSubscription SubscribeEvents()
    {
        return Events.Subscribe();
    }

    public List<(string Kind, string Detail)> ApiAuditEvents { get; } = [];

    public Task RecordApiAuditAsync(string kind, string detail, CancellationToken ct = default)
    {
        ApiAuditEvents.Add((kind, detail));
        return Task.CompletedTask;
    }
}
