using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Mecmon.Api;
using Mecmon.Core;
using Mecmon.Storage;

namespace Mecmon.Api.Tests;

public sealed class ApiEndpointTests
{
    [Fact]
    public async Task Status_and_device_return_structure()
    {
        var backend = new FakeApiBackend
        {
            Status = CreateStatus(connected: true),
        };
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();

        using var statusResponse = await client.GetAsync(new Uri("/api/v1/status", UriKind.Relative));
        var statusJson = await statusResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, statusResponse.StatusCode);
        using (var document = JsonDocument.Parse(statusJson))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("connected").GetBoolean());
            Assert.Equal("mec0003", root.GetProperty("device").GetProperty("driverId").GetString());
            Assert.Equal(237.0, root.GetProperty("sample").GetProperty("inputVoltage").GetDouble());
            Assert.True(root.GetProperty("sample").GetProperty("flags").GetProperty("onBattery").GetBoolean());
            Assert.Equal("OB", root.GetProperty("sample").GetProperty("statusTokens")[0].GetString());
            Assert.Equal("onBattery", root.GetProperty("policy").GetProperty("state").GetString());
        }

        using var deviceResponse = await client.GetAsync(new Uri("/api/v1/device", UriKind.Relative));
        var deviceJson = await deviceResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, deviceResponse.StatusCode);
        using (var document = JsonDocument.Parse(deviceJson))
        {
            Assert.Equal("mec0003", document.RootElement.GetProperty("driverId").GetString());
            Assert.Equal("V3.8", document.RootElement.GetProperty("identity").GetProperty("firmware").GetString());
        }
    }

    [Fact]
    public async Task Device_returns_not_found_when_disconnected()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/v1/device", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("No UPS device", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bearer_token_protects_api_but_not_health()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend, "secret-token");
        using var anonymous = server.CreateClient();
        using var wrong = server.CreateClient("wrong");
        using var authorized = server.CreateClient("secret-token");

        using var health = await anonymous.GetAsync(new Uri("/health", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        using var missing = await anonymous.GetAsync(new Uri("/api/v1/status", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Contains("Bearer", missing.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);

        using var invalid = await wrong.GetAsync(new Uri("/api/v1/config", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);

        using var allowed = await authorized.GetAsync(new Uri("/api/v1/status", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Config_get_and_put_round_trip_with_validation()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();

        using (var response = await client.GetAsync(new Uri("/api/v1/config", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var config = ConfigJson.Deserialize(await response.Content.ReadAsStringAsync());
            Assert.False(config.Shutdown.DryRun);
        }

        var updated = new MecmonConfig
        {
            Shutdown = new ShutdownPolicyOptions { DryRun = true, UpsOutputDelayMinutes = 4 },
            Log = new LogConfig { Level = LogLevel.Debug },
        };
        var body = ConfigJson.Serialize(updated);
        using (var request = new HttpRequestMessage(HttpMethod.Put, new Uri("/api/v1/config", UriKind.Relative)))
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var saved = ConfigJson.Deserialize(await response.Content.ReadAsStringAsync());
            Assert.True(saved.Shutdown.DryRun);
            Assert.Equal(4, saved.Shutdown.UpsOutputDelayMinutes);
            Assert.Equal(LogLevel.Debug, saved.Log.Level);
            Assert.True(backend.Config.Shutdown.DryRun);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Put, new Uri("/api/v1/config", UriKind.Relative)))
        {
            request.Content = new StringContent(
                body.Replace("\"maxSizeMb\": 50", "\"maxSizeMb\": 51", StringComparison.Ordinal),
                Encoding.UTF8,
                "application/json");
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errorBody = await response.Content.ReadAsStringAsync();
            Assert.Contains("history.maxSizeMb", errorBody, StringComparison.Ordinal);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Put, new Uri("/api/v1/config", UriKind.Relative)))
        {
            request.Content = new StringContent("{ broken", Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task Commands_resolve_ids_and_map_result_statuses()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();

        using (var response = await PostCommandAsync(client, "battery_test_10s"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("\"status\":\"ok\"", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var response = await PostCommandAsync(client, "battery_test_minutes", 5))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using (var response = await PostCommandAsync(client, "cancel_shutdown"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using (var response = await PostCommandAsync(client, "shutdown_os_and_ups"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Collection(
            backend.ReceivedCommands,
            first =>
            {
                Assert.Equal("battery_test_10s", first.Id);
                Assert.Equal(UpsCommandKind.BatteryTestQuick, first.Command?.Kind);
            },
            second =>
            {
                Assert.Equal("battery_test_minutes", second.Id);
                Assert.Equal(5, second.Command?.Minutes);
            },
            third =>
            {
                Assert.Equal("cancel_shutdown", third.Id);
                Assert.Equal(UpsCommandKind.CancelOutputOff, third.Command?.Kind);
            },
            fourth =>
            {
                Assert.Equal("shutdown_os_and_ups", fourth.Id);
                Assert.True(fourth.ShutdownOsAndUps);
                Assert.Null(fourth.Command);
            });

        using (var response = await PostCommandAsync(client, "battery_test_minutes"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using (var response = await PostCommandAsync(client, "battery_test_minutes", 0))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using (var response = await PostCommandAsync(client, "unknown_command"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        backend.CommandHandler = static command => new ApiCommandResponse(command.Id, "notSupported", null);
        using (var response = await PostCommandAsync(client, "switch_buzzer"))
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }

        backend.CommandHandler = static command => new ApiCommandResponse(command.Id, "failed", "boom");
        using (var response = await PostCommandAsync(client, "switch_buzzer"))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Contains("boom", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        backend.CommandHandler = static command => new ApiCommandResponse(command.Id, "unavailable", "no ups");
        using (var response = await PostCommandAsync(client, "switch_buzzer"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
    }

    [Fact]
    public async Task History_query_parses_range_and_aggregates_by_step()
    {
        var backend = new FakeApiBackend();
        var start = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
        backend.Samples.Add(CreateSample(start, 237.0, UpsFlags.None));
        backend.Samples.Add(CreateSample(start.AddSeconds(10), 239.0, UpsFlags.OnBattery));
        backend.Samples.Add(CreateSample(start.AddMinutes(1), 240.0, UpsFlags.None));
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();

        var from = start.ToUnixTimeSeconds();
        var to = start.AddMinutes(2).ToUnixTimeSeconds();
        using var response = await client.GetAsync(new Uri(
            FormattableString.Invariant($"/api/v1/history?from={from}&to={to}&step=60s"),
            UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(1), backend.LastStep);
        Assert.Equal(start, backend.LastFrom);
        Assert.Equal(start.AddMinutes(2), backend.LastTo);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal(60.0, root.GetProperty("stepSeconds").GetDouble());
        var samples = root.GetProperty("samples");
        Assert.Equal(2, samples.GetArrayLength());
        Assert.Equal(2, samples[0].GetProperty("sampleCount").GetInt32());
        Assert.Equal(238.0, samples[0].GetProperty("inputVoltage").GetDouble(), 6);
        Assert.True(samples[0].GetProperty("flags").GetProperty("onBattery").GetBoolean());
        Assert.Equal(1, samples[1].GetProperty("sampleCount").GetInt32());
        Assert.Equal(240.0, samples[1].GetProperty("inputVoltage").GetDouble(), 6);

        using var raw = await client.GetAsync(new Uri(
            FormattableString.Invariant($"/api/v1/history?from={from}&to={to}"),
            UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, raw.StatusCode);
        Assert.Null(backend.LastStep);
        using var rawDocument = JsonDocument.Parse(await raw.Content.ReadAsStringAsync());
        Assert.Equal(3, rawDocument.RootElement.GetProperty("samples").GetArrayLength());

        using var badStep = await client.GetAsync(new Uri(
            FormattableString.Invariant($"/api/v1/history?from={from}&to={to}&step=zero"),
            UriKind.Relative));
        Assert.Equal(HttpStatusCode.BadRequest, badStep.StatusCode);

        using var badRange = await client.GetAsync(new Uri(
            FormattableString.Invariant($"/api/v1/history?from={to}&to={from}"),
            UriKind.Relative));
        Assert.Equal(HttpStatusCode.BadRequest, badRange.StatusCode);
    }

    [Fact]
    public async Task History_events_endpoint_returns_persisted_events()
    {
        var backend = new FakeApiBackend();
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        backend.HistoryEvents.Add(new ApiHistoryEvent(7, timestamp, "power_lost", "mains"));
        backend.HistoryEvents.Add(new ApiHistoryEvent(8, timestamp.AddMinutes(1), "power_restored", null));
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/v1/history/events?limit=5&order=asc", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal(2, root.GetProperty("total").GetInt64());
        Assert.False(root.GetProperty("hasMore").GetBoolean());
        var events = root.GetProperty("events");
        Assert.Equal(2, events.GetArrayLength());
        Assert.Equal("power_lost", events[0].GetProperty("kind").GetString());
        Assert.Equal("mains", events[0].GetProperty("detail").GetString());

        using var page = await client.GetAsync(new Uri("/api/v1/history/events?limit=1&offset=1", UriKind.Relative));
        using var pageDocument = JsonDocument.Parse(await page.Content.ReadAsStringAsync());
        var pageRoot = pageDocument.RootElement;
        Assert.Equal(2, pageRoot.GetProperty("total").GetInt64());
        Assert.Equal(1, pageRoot.GetProperty("events").GetArrayLength());
        Assert.False(pageRoot.GetProperty("hasMore").GetBoolean());
        Assert.Equal("power_lost", pageRoot.GetProperty("events")[0].GetProperty("kind").GetString());

        using var bad = await client.GetAsync(new Uri("/api/v1/history/events?limit=0", UriKind.Relative));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task History_stats_returns_backend_data()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/v1/history/stats", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal(29.3, root.GetProperty("bytesPerRow").GetDouble());
        Assert.Equal(41.5, root.GetProperty("effectiveRetentionDays").GetDouble());
        Assert.Equal(10, root.GetProperty("sampleCount").GetInt64());
        Assert.Equal("2026-01-01T00:00:00+00:00", root.GetProperty("oldestSample").GetString());
    }

    [Fact]
    public async Task Events_stream_publishes_sse_frames()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        using var response = await client.GetAsync(
            new Uri("/api/v1/events", UriKind.Relative),
            HttpCompletionOption.ResponseHeadersRead,
            cts.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);
        var first = await reader.ReadLineAsync(cts.Token);
        Assert.Equal(": connected", first);

        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        backend.Events.Publish(new ApiEvent(timestamp, "power_lost", "mains", null));

        string? eventLine = null;
        string? dataLine = null;
        while (dataLine is null)
        {
            var line = await reader.ReadLineAsync(cts.Token);
            Assert.NotNull(line);
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                eventLine = line;
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                dataLine = line;
            }
        }

        Assert.Equal("event: power_lost", eventLine);
        using var document = JsonDocument.Parse(dataLine![6..]);
        Assert.Equal("power_lost", document.RootElement.GetProperty("kind").GetString());
        Assert.Equal("mains", document.RootElement.GetProperty("detail").GetString());
        cts.Cancel();
    }

    [Fact]
    public async Task Test_notification_endpoint_validates_channel_and_returns_results()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();

        using (var response = await client.PostAsync(
            new Uri("/api/v1/notify/test", UriKind.Relative),
            new StringContent("{}", Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Null(backend.LastTestNotificationChannel);
            Assert.Contains("\"ok\":true", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var response = await client.PostAsync(
            new Uri("/api/v1/notify/test", UriKind.Relative),
            new StringContent("{\"channel\":\"SMTP\"}", Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("smtp", backend.LastTestNotificationChannel);
        }

        backend.TestNotificationHandler = static channel => new ApiTestNotificationResponse(
            false,
            "One or more notification channels failed.",
            [new ApiNotificationChannelResult(channel ?? "all", false, "boom")]);
        using (var response = await client.PostAsync(
            new Uri("/api/v1/notify/test", UriKind.Relative),
            new StringContent("{\"channel\":\"webhook\"}", Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("\"ok\":false", body, StringComparison.Ordinal);
            Assert.Contains("\"error\":\"boom\"", body, StringComparison.Ordinal);
        }

        using (var response = await client.PostAsync(
            new Uri("/api/v1/notify/test", UriKind.Relative),
            new StringContent("{\"channel\":\"pager\"}", Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using (var response = await client.PostAsync(
            new Uri("/api/v1/notify/test", UriKind.Relative),
            new StringContent("{broken", Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task Static_web_root_serves_browser_shell_without_swallowing_api_routes()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            FormattableString.Invariant($"mecmon-webroot-{Guid.NewGuid():N}"));
        _ = Directory.CreateDirectory(Path.Combine(root, "assets"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "index.html"), "<html>mecmon ui</html>");
            await File.WriteAllTextAsync(Path.Combine(root, "assets", "app.js"), "console.log('mecmon');");
            var backend = new FakeApiBackend();
            await using var server = await TestApiServer.StartAsync(backend, staticWebRoot: root);
            using var client = server.CreateClient();

            using (var response = await client.GetAsync(new Uri("/", UriKind.Relative)))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Contains("mecmon ui", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            using (var response = await client.GetAsync(new Uri("/assets/app.js", UriKind.Relative)))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Contains("console.log", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            using (var response = await client.GetAsync(new Uri("/settings", UriKind.Relative)))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Contains("mecmon ui", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            using (var response = await client.GetAsync(new Uri("/api/v1/unknown", UriKind.Relative)))
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Agents_endpoint_is_reserved_for_later_phase()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();

        using var list = await client.GetAsync(new Uri("/api/v1/agents", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal("{\"agents\":[]}", await list.Content.ReadAsStringAsync());

        using var add = await client.PostAsync(
            new Uri("/api/v1/agents", UriKind.Relative),
            new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.NotImplemented, add.StatusCode);

        using var remove = await client.DeleteAsync(new Uri("/api/v1/agents/agent-1", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotImplemented, remove.StatusCode);
    }

    [Fact]
    public void HistoryAggregation_aligns_buckets_and_averages_values()
    {
        var start = new DateTimeOffset(2026, 1, 2, 0, 0, 20, TimeSpan.Zero);
        var samples = new[]
        {
            new HistorySample(start, 230.0, null, 231.0, 10, 50.0, 13.0, 25.0, UpsFlags.None),
            new HistorySample(start.AddSeconds(10), 240.0, null, 233.0, 20, 51.0, 14.0, 27.0, UpsFlags.AvrActive),
            new HistorySample(start.AddSeconds(50), 250.0, null, 235.0, null, null, null, null, UpsFlags.None),
        };

        var aggregated = HistoryAggregation.Aggregate(samples, TimeSpan.FromSeconds(60));

        Assert.Equal(2, aggregated.Length);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero), aggregated[0].Timestamp);
        Assert.Equal(2, aggregated[0].SampleCount);
        Assert.Equal(235.0, aggregated[0].InputVoltage!.Value, 6);
        Assert.Equal(232.0, aggregated[0].OutputVoltage!.Value, 6);
        Assert.Equal(15, aggregated[0].LoadPercent);
        Assert.Equal(50.5, aggregated[0].FrequencyHz!.Value, 6);
        Assert.True(aggregated[0].Flags.AvrActive);
        Assert.False(aggregated[0].Flags.OnBattery);

        Assert.Equal(1, aggregated[1].SampleCount);
        Assert.Equal(250.0, aggregated[1].InputVoltage!.Value, 6);
        Assert.Null(aggregated[1].LoadPercent);
        Assert.Null(aggregated[1].FrequencyHz);
    }

    private static ApiStatusResponse CreateStatus(bool connected)
    {
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var device = new ApiDeviceInfo(
            "fake://mec0003",
            "mec0003",
            "MEC0003",
            "mec0003",
            "https://github.com/gersur/mecmon",
            new ApiDeviceIdentity(null, "V3.8", null, null),
            new ApiDeviceCapabilities(
                ["inputVoltage", "outputVoltage"],
                ["battery_test_10s"],
                [new ApiDelayOption("3m", 180)],
                false));
        var sample = new ApiSnapshot(
            timestamp,
            237.0,
            0.0,
            237.0,
            37,
            50.0,
            13.4,
            29.0,
            null,
            null,
            ApiFlags.From(UpsFlags.OnBattery | UpsFlags.SelfTest),
            ["OB", "CAL"]);
        return new ApiStatusResponse(
            timestamp,
            connected,
            connected ? device : null,
            connected ? sample : null,
            false,
            null,
            new ApiPolicyStatus("onBattery", timestamp, timestamp, timestamp.AddMinutes(2), null, false));
    }

    private static HistorySample CreateSample(DateTimeOffset timestamp, double inputVoltage, UpsFlags flags)
    {
        return new HistorySample(
            timestamp,
            inputVoltage,
            0.0,
            237.0,
            37,
            50.0,
            13.4,
            29.0,
            flags);
    }

    private static Task<HttpResponseMessage> PostCommandAsync(
        HttpClient client,
        string id,
        int? minutes = null)
    {
        var json = minutes is { } value
            ? FormattableString.Invariant($"{{\"id\":\"{id}\",\"minutes\":{value}}}")
            : FormattableString.Invariant($"{{\"id\":\"{id}\"}}");
        return client.PostAsync(
            new Uri("/api/v1/commands", UriKind.Relative),
            new StringContent(json, Encoding.UTF8, "application/json"));
    }
}
