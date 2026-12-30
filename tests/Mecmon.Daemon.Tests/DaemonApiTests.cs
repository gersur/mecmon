using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Mecmon.Core;
using Mecmon.Daemon;
using Mecmon.Platform;
using Mecmon.Storage;

namespace Mecmon.Daemon.Tests;

public sealed class DaemonApiTests
{
    [Fact]
    public async Task Daemon_serves_api_status_commands_history_and_config_toggle()
    {
        var port = GetFreePort();
        using var paths = new TempPaths();
        WriteConfig(paths, port, httpEnabled: true, dryRun: true);
        var log = new BufferWriter();
        var power = new FakeSystemPower();
        var notifier = new FakeSystemdNotifier();
        using var host = new DaemonHost(
            paths,
            logWriter: log,
            systemPower: power,
            systemdNotifier: notifier);
        using var cts = new CancellationTokenSource();
        var running = host.RunAsync(cts.Token);
        using var client = CreateClient(port);

        JsonElement status = default;
        await WaitUntilAsync(async () =>
        {
            var body = await TryGetStringAsync(client, "/api/v1/status");
            if (body is null)
            {
                return false;
            }

            using var document = JsonDocument.Parse(body);
            status = document.RootElement.Clone();
            return status.GetProperty("connected").GetBoolean() &&
                status.TryGetProperty("sample", out var sample) &&
                sample.ValueKind == JsonValueKind.Object;
        }, TimeSpan.FromSeconds(8));

        Assert.Equal("mec0003", status.GetProperty("device").GetProperty("driverId").GetString());
        Assert.Equal("V3.8", status.GetProperty("device").GetProperty("identity").GetProperty("firmware").GetString());
        var tokens = status.GetProperty("sample").GetProperty("statusTokens");
        var tokenValues = tokens.EnumerateArray().Select(static item => item.GetString()).ToArray();
        Assert.Contains("OL", tokenValues);

        await WaitUntilAsync(async () =>
        {
            var statsBody = await TryGetStringAsync(client, "/api/v1/history/stats");
            if (statsBody is null)
            {
                return false;
            }

            using var document = JsonDocument.Parse(statsBody);
            return document.RootElement.GetProperty("sampleCount").GetInt64() >= 1;
        }, TimeSpan.FromSeconds(8));

        using (var historyResponse = await client.GetAsync(
            new Uri("/api/v1/history?step=60", UriKind.Relative),
            CancellationToken.None))
        {
            Assert.Equal(HttpStatusCode.OK, historyResponse.StatusCode);
            var historyBody = await historyResponse.Content.ReadAsStringAsync(CancellationToken.None);
            Assert.Contains("\"samples\":", historyBody, StringComparison.Ordinal);
        }

        using (var dryRunResponse = await PostCommandAsync(client, "shutdown_os_and_ups"))
        {
            Assert.Equal(HttpStatusCode.OK, dryRunResponse.StatusCode);
            var body = await dryRunResponse.Content.ReadAsStringAsync(CancellationToken.None);
            Assert.Contains("\"status\":\"ok\"", body, StringComparison.Ordinal);
            Assert.Contains("\"reason\":\"dry-run\"", body, StringComparison.Ordinal);
        }

        Assert.Equal(0, power.Calls);

        MecmonConfig config;
        using (var configResponse = await client.GetAsync(new Uri("/api/v1/config", UriKind.Relative), CancellationToken.None))
        {
            Assert.Equal(HttpStatusCode.OK, configResponse.StatusCode);
            config = ConfigJson.Deserialize(await configResponse.Content.ReadAsStringAsync(CancellationToken.None));
        }

        Assert.True(config.Shutdown.DryRun);
        var updated = config with { Shutdown = config.Shutdown with { DryRun = false } };
        using (var request = new HttpRequestMessage(HttpMethod.Put, new Uri("/api/v1/config", UriKind.Relative)))
        {
            request.Content = new StringContent(ConfigJson.Serialize(updated), Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, CancellationToken.None);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await WaitUntilAsync(
            () => Task.FromResult(log.Text.Contains("Configuration reloaded", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(5));

        using (var shutdownResponse = await PostCommandAsync(client, "shutdown_os_and_ups"))
        {
            Assert.Equal(HttpStatusCode.OK, shutdownResponse.StatusCode);
            var body = await shutdownResponse.Content.ReadAsStringAsync(CancellationToken.None);
            Assert.Contains("\"status\":\"ok\"", body, StringComparison.Ordinal);
        }

        Assert.Equal(1, power.Calls);

        using (var commandResponse = await PostCommandAsync(client, "battery_test_10s"))
        {
            Assert.Equal(HttpStatusCode.OK, commandResponse.StatusCode);
        }

        await cts.CancelAsync();
        var exitCode = await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, exitCode);
        Assert.Equal(["ready", "stopping"], notifier.States);
    }

    [Fact]
    public async Task Daemon_sends_test_notifications_and_notifies_on_policy_events()
    {
        var port = GetFreePort();
        using var paths = new TempPaths();
        WriteConfig(paths, port, httpEnabled: true, dryRun: true);
        var notifier = new FakeUserNotifier();
        using var host = new DaemonHost(
            paths,
            logWriter: new BufferWriter(),
            systemPower: new FakeSystemPower(),
            systemdNotifier: new FakeSystemdNotifier(),
            userNotifier: notifier);
        using var cts = new CancellationTokenSource();
        var running = host.RunAsync(cts.Token);
        using var client = CreateClient(port);

        await WaitUntilAsync(async () =>
        {
            var body = await TryGetStringAsync(client, "/api/v1/status");
            return body is not null &&
                body.Contains("\"connected\":true", StringComparison.Ordinal) &&
                body.Contains("\"sample\":{", StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(8));

        using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/notify/test", UriKind.Relative)))
        {
            request.Content = new StringContent("{\"channel\":\"desktop\"}", Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, CancellationToken.None);
            var body = await response.Content.ReadAsStringAsync(CancellationToken.None);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("\"ok\":true", body, StringComparison.Ordinal);
            Assert.Contains("\"channel\":\"desktop\"", body, StringComparison.Ordinal);
        }

        await WaitUntilAsync(
            () => Task.FromResult(notifier.Items.Any(item => item.EventKind == "test")),
            TimeSpan.FromSeconds(5));

        using (var response = await PostCommandAsync(client, "shutdown_os_and_ups"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await WaitUntilAsync(
            () => Task.FromResult(notifier.Items.Any(item => item.EventKind == "shutdown_started")),
            TimeSpan.FromSeconds(5));
        var shutdownNotification = notifier.Items.First(item => item.EventKind == "shutdown_started");
        Assert.Equal("mecmon: Shutdown started", shutdownNotification.Title);
        Assert.Contains("dry-run", shutdownNotification.Message, StringComparison.Ordinal);
        Assert.Equal(UserNotificationSeverity.Critical, shutdownNotification.Severity);

        await cts.CancelAsync();
        var exitCode = await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Daemon_can_enable_and_disable_http_listener_via_config_reload()
    {
        var port = GetFreePort();
        using var paths = new TempPaths();
        WriteConfig(paths, port, httpEnabled: false, dryRun: true);
        var log = new BufferWriter();
        using var host = new DaemonHost(
            paths,
            logWriter: log,
            systemPower: new FakeSystemPower(),
            systemdNotifier: new FakeSystemdNotifier());
        using var cts = new CancellationTokenSource();
        var running = host.RunAsync(cts.Token);

        await WaitUntilAsync(
            () => Task.FromResult(log.Text.Contains("Monitoring UPS", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(5));

        WriteConfig(paths, port, httpEnabled: true, dryRun: true);
        using var client = CreateClient(port);
        await WaitUntilAsync(async () =>
        {
            var body = await TryGetStringAsync(client, "/health");
            return body is not null && body.Contains("\"status\":\"ok\"", StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(8));

        MecmonConfig config;
        using (var response = await client.GetAsync(new Uri("/api/v1/config", UriKind.Relative), CancellationToken.None))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            config = ConfigJson.Deserialize(await response.Content.ReadAsStringAsync(CancellationToken.None));
        }

        var disabled = config with
        {
            Api = config.Api with
            {
                Http = config.Api.Http with { Enabled = false },
            },
        };
        using (var request = new HttpRequestMessage(HttpMethod.Put, new Uri("/api/v1/config", UriKind.Relative)))
        {
            request.Content = new StringContent(ConfigJson.Serialize(disabled), Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, CancellationToken.None);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("\"enabled\":false", await response.Content.ReadAsStringAsync(CancellationToken.None), StringComparison.Ordinal);
        }

        await WaitUntilAsync(async () =>
        {
            try
            {
                using var probe = new TcpClient();
                using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
                await probe.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                return false;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                return true;
            }
        }, TimeSpan.FromSeconds(8));

        await cts.CancelAsync();
        var exitCode = await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, exitCode);
    }

    private static void WriteConfig(TempPaths paths, int port, bool httpEnabled, bool dryRun)
    {
        var config = new MecmonConfig
        {
            Device = new DeviceConfig
            {
                Transport = DeviceTransportMode.Fake,
                SampleIntervalSeconds = 1,
                DiscoveryIntervalSeconds = 1,
            },
            Shutdown = new ShutdownPolicyOptions { DryRun = dryRun },
            History = new HistoryOptions { Enabled = true, BatchCommitSeconds = 1 },
            Api = new ApiConfig
            {
                Http = new HttpApiConfig
                {
                    Enabled = httpEnabled,
                    Listen = FormattableString.Invariant($"127.0.0.1:{port}"),
                },
            },
        };
        File.WriteAllText(paths.ConfigFile, ConfigJson.Serialize(config));
    }

    private static HttpClient CreateClient(int port)
    {
        return new HttpClient
        {
            BaseAddress = new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", port).Uri,
            Timeout = TimeSpan.FromSeconds(5),
        };
    }

    private static async Task<string?> TryGetStringAsync(HttpClient client, string path)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return null;
        }
    }

    private static Task<HttpResponseMessage> PostCommandAsync(HttpClient client, string id)
    {
        var json = FormattableString.Invariant($"{{\"id\":\"{id}\"}}");
        return client.PostAsync(
            new Uri("/api/v1/commands", UriKind.Relative),
            new StringContent(json, Encoding.UTF8, "application/json"));
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!await condition().ConfigureAwait(false))
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Timed out waiting for the daemon condition.");
            }

            await Task.Delay(20).ConfigureAwait(false);
        }
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class BufferWriter : StringWriter
    {
        private readonly object _gate = new();

        public string Text
        {
            get
            {
                lock (_gate)
                {
                    return ToString();
                }
            }
        }

        public override void WriteLine(string? value)
        {
            lock (_gate)
            {
                base.WriteLine(value);
            }
        }
    }

    private sealed class FakeUserNotifier : IUserNotifier
    {
        private readonly object _gate = new();
        private readonly List<UserNotification> _items = [];

        public UserNotification[] Items
        {
            get
            {
                lock (_gate)
                {
                    return [.. _items];
                }
            }
        }

        public ValueTask NotifyAsync(UserNotification notification, CancellationToken ct = default)
        {
            lock (_gate)
            {
                _items.Add(notification);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeSystemPower : ISystemPower
    {
        public int Calls { get; private set; }

        public Task<bool> RequestShutdownAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeSystemdNotifier : ISystemdNotifier
    {
        public List<string> States { get; } = [];

        public ValueTask NotifyReadyAsync(CancellationToken ct = default)
        {
            States.Add("ready");
            return ValueTask.CompletedTask;
        }

        public ValueTask NotifyStoppingAsync(CancellationToken ct = default)
        {
            States.Add("stopping");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TempPaths : IPaths, IDisposable
    {
        public TempPaths()
        {
            _ = Directory.CreateDirectory(Root);
        }

        public string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            FormattableString.Invariant($"mecmon-daemon-api-test-{Guid.NewGuid():N}"));

        public string ConfigDirectory => Root;

        public string ConfigFile => Path.Combine(Root, "mecmon.json");

        public string DataDirectory => Path.Combine(Root, "data");

        public string DatabaseFile => Path.Combine(DataDirectory, "history.db");

        public string? ApiSocketPath => null;

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
