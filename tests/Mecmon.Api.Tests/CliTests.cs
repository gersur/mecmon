using System.Globalization;
using Mecmon.Api;
using Mecmon.Core;

namespace Mecmon.Api.Tests;

public sealed class CliTests
{
    [Fact]
    public async Task Status_prints_summary_and_raw_json()
    {
        var backend = new FakeApiBackend
        {
            Status = CreateStatus(),
        };
        await using var server = await TestApiServer.StartAsync(backend);

        var summary = await RunCliAsync(["status", "--url", server.Url]);
        Assert.Equal(0, summary.Code);
        Assert.Contains("UPS: connected", summary.Output, StringComparison.Ordinal);
        Assert.Contains("Device: fake://mec0003 (mec0003 / MEC0003)", summary.Output, StringComparison.Ordinal);
        Assert.Contains("Readings: in=237.0 V", summary.Output, StringComparison.Ordinal);
        Assert.Contains("Status: OL", summary.Output, StringComparison.Ordinal);
        Assert.Contains("Policy: onMains", summary.Output, StringComparison.Ordinal);

        var json = await RunCliAsync(["status", "--url", server.Url, "--json"]);
        Assert.Equal(0, json.Code);
        Assert.Contains("\"connected\":true", json.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Config_set_and_get_round_trip()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend);
        var configPath = Path.Combine(
            Path.GetTempPath(),
            FormattableString.Invariant($"mecmon-cli-test-{Guid.NewGuid():N}.json"));
        try
        {
            var updated = new MecmonConfig
            {
                Shutdown = new ShutdownPolicyOptions { DryRun = true },
                Log = new LogConfig { Level = LogLevel.Debug },
            };
            await File.WriteAllTextAsync(configPath, ConfigJson.Serialize(updated));

            var set = await RunCliAsync(["config", "set", configPath, "--url", server.Url]);
            Assert.Equal(0, set.Code);
            Assert.True(backend.Config.Shutdown.DryRun);
            Assert.Equal(LogLevel.Debug, backend.Config.Log.Level);

            var get = await RunCliAsync(["config", "get", "--url", server.Url]);
            Assert.Equal(0, get.Code);
            Assert.Contains("\"level\":\"debug\"", get.Output, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(configPath))
            {
                File.Delete(configPath);
            }
        }
    }

    [Fact]
    public async Task Commands_and_shutdown_map_to_api_requests()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend);

        var timed = await RunCliAsync(
            ["command", "battery_test_minutes", "--minutes", "5", "--url", server.Url]);
        Assert.Equal(0, timed.Code);
        Assert.Contains("ok", timed.Output, StringComparison.Ordinal);
        Assert.Equal(UpsCommandKind.BatteryTestTimed, backend.ReceivedCommands[0].Command?.Kind);
        Assert.Equal(5, backend.ReceivedCommands[0].Command?.Minutes);

        var shutdown = await RunCliAsync(["shutdown", "--ups", "--url", server.Url]);
        Assert.Equal(0, shutdown.Code);
        Assert.True(backend.ReceivedCommands[1].ShutdownOsAndUps);

        backend.CommandHandler = static command =>
            new ApiCommandResponse(command.Id, "failed", "no ack");
        var failed = await RunCliAsync(["command", "switch_buzzer", "--url", server.Url]);
        Assert.Equal(1, failed.Code);
        Assert.Contains("failed", failed.Error, StringComparison.Ordinal);
        Assert.Contains("no ack", failed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notify_test_command_sends_channel_and_reports_results()
    {
        var backend = new FakeApiBackend
        {
            TestNotificationHandler = static channel => new ApiTestNotificationResponse(
                true,
                null,
                [new ApiNotificationChannelResult(channel ?? "all", true, null)]),
        };
        await using var server = await TestApiServer.StartAsync(backend);

        var ok = await RunCliAsync(["notify", "test", "--channel", "smtp", "--url", server.Url]);
        Assert.Equal(0, ok.Code);
        Assert.Equal("smtp", backend.LastTestNotificationChannel);
        Assert.Contains("smtp: ok", ok.Output, StringComparison.Ordinal);
        Assert.Contains("ok", ok.Output, StringComparison.Ordinal);

        backend.TestNotificationHandler = static channel => new ApiTestNotificationResponse(
            false,
            "One or more notification channels failed.",
            [new ApiNotificationChannelResult(channel ?? "all", false, "connection refused")]);
        var failed = await RunCliAsync(["notify", "test", "--channel", "smtp", "--url", server.Url]);
        Assert.Equal(1, failed.Code);
        Assert.Contains("connection refused", failed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bearer_token_is_sent_from_option()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend, "secret");

        var missing = await RunCliAsync(["status", "--url", server.Url]);
        Assert.Equal(1, missing.Code);
        Assert.Contains("Unauthorized", missing.Error, StringComparison.Ordinal);

        var allowed = await RunCliAsync(["status", "--url", server.Url, "--token", "secret"]);
        Assert.Equal(0, allowed.Code);
        Assert.Contains("UPS: not connected", allowed.Output, StringComparison.Ordinal);
    }

    private static async Task<(int Code, string Output, string Error)> RunCliAsync(string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Console.SetOut(output);
        Console.SetError(error);
        try
        {
            var code = await Mecmon.Cli.Program.Main(args);
            return (code, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static ApiStatusResponse CreateStatus()
    {
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        return new ApiStatusResponse(
            timestamp,
            true,
            new ApiDeviceInfo(
                "fake://mec0003",
                "mec0003",
                "MEC0003",
                "mec0003",
                "https://github.com/gersur/mecmon",
                new ApiDeviceIdentity(null, "V3.8", null, null),
                new ApiDeviceCapabilities(["inputVoltage"], ["battery_test_10s"], [], false)),
            new ApiSnapshot(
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
                ApiFlags.From(UpsFlags.None),
                ["OL"]),
            false,
            null,
            new ApiPolicyStatus("onMains", timestamp, null, null, null, false));
    }
}
