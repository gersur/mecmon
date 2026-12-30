using System.Net.Http;
using System.Text;
using System.Text.Json;
using Mecmon.Core;

namespace Mecmon.Ui;

public sealed class HttpUpsClient : IUpsClient
{
    private readonly HttpClient _client;

    public HttpUpsClient(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public async Task<UiStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var response = await SendRawAsync(HttpMethod.Get, "/api/v1/status", null, ct).ConfigureAwait(false);
        EnsureSuccess(response);
        return Deserialize(response.Body, UiJsonContext.Default.UiStatus);
    }

    public async Task<MecmonConfig> GetConfigAsync(CancellationToken ct = default)
    {
        var response = await SendRawAsync(HttpMethod.Get, "/api/v1/config", null, ct).ConfigureAwait(false);
        EnsureSuccess(response);
        try
        {
            return ConfigJson.Deserialize(response.Body);
        }
        catch (Exception ex) when (ex is ConfigLoadException or ConfigValidationException)
        {
            throw new UiApiException(FormattableString.Invariant($"Invalid configuration from daemon: {ex.Message}"), ex);
        }
    }

    public async Task<MecmonConfig> SaveConfigAsync(MecmonConfig config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var response = await SendRawAsync(
            HttpMethod.Put,
            "/api/v1/config",
            ConfigJson.Serialize(config),
            ct).ConfigureAwait(false);
        EnsureSuccess(response);
        try
        {
            return ConfigJson.Deserialize(response.Body);
        }
        catch (Exception ex) when (ex is ConfigLoadException or ConfigValidationException)
        {
            throw new UiApiException(FormattableString.Invariant($"Invalid configuration from daemon: {ex.Message}"), ex);
        }
    }

    public async Task<UiCommandResponse> SendCommandAsync(
        string id,
        int? minutes,
        CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(
            new UiCommandRequest(id, minutes),
            UiJsonContext.Default.UiCommandRequest);
        var response = await SendRawAsync(HttpMethod.Post, "/api/v1/commands", json, ct).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            try
            {
                var commandResponse = JsonSerializer.Deserialize(
                    response.Body,
                    UiJsonContext.Default.UiCommandResponse);
                if (commandResponse is not null && !string.IsNullOrWhiteSpace(commandResponse.Status))
                {
                    return commandResponse;
                }
            }
            catch (JsonException)
            {
            }

            throw CreateError(response);
        }

        return Deserialize(response.Body, UiJsonContext.Default.UiCommandResponse);
    }

    public async Task<UiHistoryResponse> GetHistoryAsync(
        DateTimeOffset fromTime,
        DateTimeOffset toTime,
        TimeSpan stepInterval,
        CancellationToken ct = default)
    {
        if (stepInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(stepInterval), "Step must be positive.");
        }

        var seconds = Math.Max(1, (long)Math.Round(stepInterval.TotalSeconds, MidpointRounding.AwayFromZero));
        var path = FormattableString.Invariant(
            $"/api/v1/history?from={fromTime.ToUnixTimeSeconds()}&to={toTime.ToUnixTimeSeconds()}&step={seconds}");
        var response = await SendRawAsync(HttpMethod.Get, path, null, ct).ConfigureAwait(false);
        EnsureSuccess(response);
        return Deserialize(response.Body, UiJsonContext.Default.UiHistoryResponse);
    }

    public async Task<UiEventPage> GetEventsAsync(UiEventQuery query, CancellationToken ct = default)
    {
        var parameters = new List<string>(8)
        {
            FormattableString.Invariant($"from={query.From.ToUnixTimeSeconds()}"),
            FormattableString.Invariant($"to={query.To.ToUnixTimeSeconds()}"),
            FormattableString.Invariant($"offset={query.Offset}"),
            FormattableString.Invariant($"limit={query.Limit}"),
            "sort=" + Uri.EscapeDataString(query.SortBy),
            "order=" + (query.Descending ? "desc" : "asc"),
        };
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            parameters.Add("search=" + Uri.EscapeDataString(query.Search));
        }

        if (!string.IsNullOrWhiteSpace(query.Severity))
        {
            parameters.Add("severity=" + Uri.EscapeDataString(query.Severity));
        }

        if (!string.IsNullOrWhiteSpace(query.Module))
        {
            parameters.Add("module=" + Uri.EscapeDataString(query.Module));
        }

        var path = "/api/v1/history/events?" + string.Join('&', parameters);
        var response = await SendRawAsync(HttpMethod.Get, path, null, ct).ConfigureAwait(false);
        EnsureSuccess(response);
        var parsed = Deserialize(response.Body, UiJsonContext.Default.UiHistoryEventsResponse);
        return new UiEventPage(parsed.Events, parsed.Total, parsed.Offset, parsed.Limit, parsed.HasMore);
    }

    public async Task<UiHistoryStats> GetHistoryStatsAsync(CancellationToken ct = default)
    {
        var response = await SendRawAsync(HttpMethod.Get, "/api/v1/history/stats", null, ct).ConfigureAwait(false);
        EnsureSuccess(response);
        return Deserialize(response.Body, UiJsonContext.Default.UiHistoryStats);
    }

    public async Task<UiTestNotificationResponse> SendTestNotificationAsync(
        string? channel,
        CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(
            new UiTestNotificationRequest(channel),
            UiJsonContext.Default.UiTestNotificationRequest);
        var response = await SendRawAsync(HttpMethod.Post, "/api/v1/notify/test", json, ct).ConfigureAwait(false);
        EnsureSuccess(response);
        return Deserialize(response.Body, UiJsonContext.Default.UiTestNotificationResponse);
    }

    public async IAsyncEnumerable<UiEvent> SubscribeEventsAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        using var response = await _client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw CreateError(new RawResponse((int)response.StatusCode, false, body));
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (!line.StartsWith("data: ", StringComparison.Ordinal))
            {
                continue;
            }

            UiEvent? apiEvent;
            try
            {
                apiEvent = JsonSerializer.Deserialize(line[6..], UiJsonContext.Default.UiEvent);
            }
            catch (JsonException)
            {
                continue;
            }

            if (apiEvent is not null)
            {
                yield return apiEvent;
            }
        }
    }

    private async Task<RawResponse> SendRawAsync(
        HttpMethod method,
        string path,
        string? json,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return new RawResponse((int)response.StatusCode, response.IsSuccessStatusCode, body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UiApiException("Timed out contacting the daemon API.");
        }
        catch (HttpRequestException ex)
        {
            throw new UiApiException(FormattableString.Invariant($"Cannot reach the daemon API: {ex.Message}"), ex);
        }
    }

    private static T Deserialize<T>(string body, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        try
        {
            return JsonSerializer.Deserialize(body, typeInfo) ??
                throw new UiApiException("The daemon returned an empty response.");
        }
        catch (JsonException ex)
        {
            throw new UiApiException(FormattableString.Invariant($"Invalid response from daemon: {ex.Message}"), ex);
        }
    }

    private static void EnsureSuccess(RawResponse response)
    {
        if (!response.IsSuccess)
        {
            throw CreateError(response);
        }
    }

    private static UiApiException CreateError(RawResponse response)
    {
        try
        {
            using var document = JsonDocument.Parse(response.Body);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error) && error.GetString() is { } message)
            {
                if (root.TryGetProperty("errors", out var errors) &&
                    errors.ValueKind == JsonValueKind.Array &&
                    errors.GetArrayLength() > 0)
                {
                    var details = new List<string>();
                    foreach (var item in errors.EnumerateArray())
                    {
                        if (item.GetString() is { } detail)
                        {
                            details.Add(detail);
                        }
                    }

                    if (details.Count > 0)
                    {
                        return new UiApiException(FormattableString.Invariant($"{message} {string.Join("; ", details)}"));
                    }
                }

                return new UiApiException(message);
            }
        }
        catch (JsonException)
        {
        }

        return new UiApiException(FormattableString.Invariant(
            $"API request failed with HTTP {response.StatusCode}."));
    }

    private sealed record RawResponse(int StatusCode, bool IsSuccess, string Body);
}
