using Mecmon.Core;

namespace Mecmon.Ui;

public interface IUpsClient
{
    Task<UiStatus> GetStatusAsync(CancellationToken ct = default);

    Task<MecmonConfig> GetConfigAsync(CancellationToken ct = default);

    Task<MecmonConfig> SaveConfigAsync(MecmonConfig config, CancellationToken ct = default);

    Task<UiCommandResponse> SendCommandAsync(string id, int? minutes, CancellationToken ct = default);

    Task<UiHistoryResponse> GetHistoryAsync(
        DateTimeOffset fromTime,
        DateTimeOffset toTime,
        TimeSpan stepInterval,
        CancellationToken ct = default);

    Task<UiEventPage> GetEventsAsync(UiEventQuery query, CancellationToken ct = default);

    Task<UiHistoryStats> GetHistoryStatsAsync(CancellationToken ct = default);

    Task<UiTestNotificationResponse> SendTestNotificationAsync(string? channel, CancellationToken ct = default);

    IAsyncEnumerable<UiEvent> SubscribeEventsAsync(CancellationToken ct = default);
}
