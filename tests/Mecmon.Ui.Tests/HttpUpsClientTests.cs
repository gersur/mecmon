using System.Net;
using System.Net.Http;
using System.Text;
using Mecmon.Core;
using Mecmon.Ui;

namespace Mecmon.Ui.Tests;

public sealed class HttpUpsClientTests
{
    [Fact]
    public async Task Status_is_deserialized_and_bearer_header_is_sent()
    {
        var handler = new FakeHttpHandler(request => Json(
            HttpStatusCode.OK,
            """
            {
              "timestamp": "2026-01-02T03:04:05+00:00",
              "connected": true,
              "device": {
                "path": "fake://mec0003",
                "driverId": "mec0003",
                "driverDisplayName": "MEC0003",
                "identity": { "model": null, "firmware": "V3.8", "serial": null, "manufacturer": null }
              },
              "sample": {
                "timestamp": "2026-01-02T03:04:05+00:00",
                "inputVoltage": 237.0,
                "inputFaultVoltage": 0.0,
                "outputVoltage": 236.5,
                "loadPercent": 37,
                "frequencyHz": 50.0,
                "batteryVoltage": 13.4,
                "temperatureC": 29.0,
                "flags": { "onBattery": true, "batteryLow": false, "avrActive": false, "fault": false,
                           "lineInteractive": false, "selfTest": false, "shutdownActive": false, "beeperEnabled": true },
                "statusTokens": ["OB"]
              },
              "stale": false,
              "lastError": null,
              "policy": { "state": "onBattery", "stateSince": "2026-01-02T03:04:05+00:00",
                          "outageStartedAt": "2026-01-02T03:04:05+00:00", "shutdownDeadline": null,
                          "shutdownScheduledAt": null, "shutdownCommitted": false }
            }
            """));
        using var http = CreateClient(handler, "secret");
        var client = new HttpUpsClient(http);

        var status = await client.GetStatusAsync();

        Assert.Equal("Bearer", handler.LastRequest?.Headers.Authorization?.Scheme);
        Assert.Equal("secret", handler.LastRequest?.Headers.Authorization?.Parameter);
        Assert.Equal("/api/v1/status", handler.LastRequest?.RequestUri?.AbsolutePath);
        Assert.True(status.Connected);
        Assert.Equal("MEC0003", status.Device?.DriverDisplayName);
        Assert.Equal("V3.8", status.Device?.Identity.Firmware);
        Assert.Equal(237.0, status.Sample?.InputVoltage);
        Assert.Equal(236.5, status.Sample?.OutputVoltage);
        Assert.True(status.Sample?.Flags.OnBattery);
        Assert.NotNull(status.Sample);
        Assert.Equal(["OB"], status.Sample.StatusTokens);
        Assert.Equal("onBattery", status.Policy.State);
    }

    [Fact]
    public async Task Command_non_success_body_is_parsed_without_throwing()
    {
        var handler = new FakeHttpHandler(_ => Json(
            HttpStatusCode.ServiceUnavailable,
            "{\"id\":\"switch_buzzer\",\"status\":\"unavailable\",\"reason\":\"No UPS device is connected.\"}"));
        using var http = CreateClient(handler);
        var client = new HttpUpsClient(http);

        var response = await client.SendCommandAsync("switch_buzzer", null);

        Assert.Equal("switch_buzzer", response.Id);
        Assert.Equal("unavailable", response.Status);
        Assert.Equal("No UPS device is connected.", response.Reason);
        Assert.Contains("\"id\":\"switch_buzzer\"", handler.LastBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task History_query_encodes_unix_range_and_step()
    {
        var handler = new FakeHttpHandler(_ => Json(
            HttpStatusCode.OK,
            "{\"from\":\"1970-01-01T00:16:40+00:00\",\"to\":\"1970-01-01T01:16:40+00:00\",\"stepSeconds\":300,\"samples\":[]}"));
        using var http = CreateClient(handler);
        var client = new HttpUpsClient(http);

        var history = await client.GetHistoryAsync(
            DateTimeOffset.FromUnixTimeSeconds(1000),
            DateTimeOffset.FromUnixTimeSeconds(4600),
            TimeSpan.FromMinutes(5));

        Assert.Equal("/api/v1/history", handler.LastRequest?.RequestUri?.AbsolutePath);
        Assert.Equal("?from=1000&to=4600&step=300", handler.LastRequest?.RequestUri?.Query);
        Assert.Equal(300, history.StepSeconds);
        Assert.Empty(history.Samples);
    }

    [Fact]
    public async Task Error_response_becomes_ui_api_exception()
    {
        var handler = new FakeHttpHandler(_ => Json(
            HttpStatusCode.Unauthorized,
            "{\"error\":\"Unauthorized.\"}"));
        using var http = CreateClient(handler);
        var client = new HttpUpsClient(http);

        var exception = await Assert.ThrowsAsync<UiApiException>(() => client.GetStatusAsync());

        Assert.Equal("Unauthorized.", exception.Message);
    }

    [Fact]
    public async Task Config_save_puts_config_and_parses_saved_config()
    {
        var handler = new FakeHttpHandler(_ => Json(
            HttpStatusCode.OK,
            ConfigJson.Serialize(new MecmonConfig
            {
                Shutdown = new ShutdownPolicyOptions { DryRun = true },
            })));
        using var http = CreateClient(handler);
        var client = new HttpUpsClient(http);

        var saved = await client.SaveConfigAsync(new MecmonConfig
        {
            Shutdown = new ShutdownPolicyOptions { DryRun = true },
        });

        Assert.Equal(HttpMethod.Put, handler.LastRequest?.Method);
        Assert.Equal("/api/v1/config", handler.LastRequest?.RequestUri?.AbsolutePath);
        Assert.Contains("\"dryRun\": true", handler.LastBody, StringComparison.Ordinal);
        Assert.True(saved.Shutdown.DryRun);
    }

    private static HttpClient CreateClient(FakeHttpHandler handler, string? token = null)
    {
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
    {
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
    }

    private sealed class FakeHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public HttpRequestMessage? LastRequest { get; private set; }

        public string LastBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return _responder(request);
        }
    }
}
