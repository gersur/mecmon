using Mecmon.Core;

namespace Mecmon.Core.Tests;

public sealed class ConfigTests
{
    [Fact]
    public void Default_config_serializes_with_camel_case_and_documented_enum_names()
    {
        var json = ConfigJson.Serialize(new MecmonConfig());

        Assert.Contains("\"transport\": \"auto\"", json, StringComparison.Ordinal);
        Assert.Contains("\"sampleIntervalSeconds\": 2", json, StringComparison.Ordinal);
        Assert.Contains("\"upsOutput\": \"stayOff\"", json, StringComparison.Ordinal);
        Assert.Contains("\"maxSizeMb\": 50", json, StringComparison.Ordinal);
        Assert.Contains("\"level\": \"info\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Config_deserializes_all_sections_and_round_trips()
    {
        const string json = """
            {
              "device": {
                "transport": "fake",
                "vendorId": "0001",
                "productId": "0000",
                "serialPort": null,
                "sampleIntervalSeconds": 1,
                "discoveryIntervalSeconds": 3
              },
              "shutdown": {
                "onBatteryGraceSeconds": 15,
                "onBatteryLowSeconds": 5,
                "dryRun": true,
                "upsOutput": "off",
                "upsOutputDelayMinutes": 2
              },
              "history": {
                "enabled": false,
                "maxSizeMb": 10,
                "retentionDays": 7,
                "batchCommitSeconds": 5
              },
              "api": {
                "http": { "enabled": true, "listen": "127.0.0.1:9090" },
                "unixSocket": "/tmp/mecmon.sock",
                "token": "secret"
              },
              "notify": {
                "desktop": false,
                "smtp": {
                  "host": "smtp.example.com",
                  "port": 587,
                  "useTls": true,
                  "username": "u",
                  "password": "p",
                  "from": "mecmon@example.com",
                  "to": ["ops@example.com"]
                },
                "webhook": "https://example.com/hook",
                "events": ["power_lost", "battery_low"]
              },
              "agent": { "enabled": true, "listen": "127.0.0.1:9443" },
              "log": { "level": "debug" }
            }
            """;

        var config = ConfigJson.Deserialize(json);

        Assert.Equal(DeviceTransportMode.Fake, config.Device.Transport);
        Assert.Equal(1, config.Device.SampleIntervalSeconds);
        Assert.Equal(3, config.Device.DiscoveryIntervalSeconds);
        Assert.Equal(15, config.Shutdown.OnBatteryGraceSeconds);
        Assert.Equal(5, config.Shutdown.OnBatteryLowSeconds);
        Assert.True(config.Shutdown.DryRun);
        Assert.Equal(UpsOutputMode.Off, config.Shutdown.UpsOutput);
        Assert.Equal(2, config.Shutdown.UpsOutputDelayMinutes);
        Assert.False(config.History.Enabled);
        Assert.Equal(10, config.History.MaxSizeMb);
        Assert.Equal(7, config.History.RetentionDays);
        Assert.Equal(5, config.History.BatchCommitSeconds);
        Assert.True(config.Api.Http.Enabled);
        Assert.Equal("127.0.0.1:9090", config.Api.Http.Listen);
        Assert.Equal("/tmp/mecmon.sock", config.Api.UnixSocket);
        Assert.Equal("secret", config.Api.Token);
        Assert.False(config.Notify.Desktop);
        Assert.Equal("smtp.example.com", config.Notify.Smtp?.Host);
        Assert.Equal(["power_lost", "battery_low"], config.Notify.Events);
        Assert.True(config.Agent.Enabled);
        Assert.Equal(LogLevel.Debug, config.Log.Level);

        var roundTrip = ConfigJson.Deserialize(ConfigJson.Serialize(config));

        Assert.Equal(config.Device, roundTrip.Device);
        Assert.Equal(config.Shutdown, roundTrip.Shutdown);
        Assert.Equal(config.History, roundTrip.History);
        Assert.Equal(config.Api.Http, roundTrip.Api.Http);
        Assert.Equal(config.Api.Token, roundTrip.Api.Token);
        Assert.Equal(config.Notify.Webhook, roundTrip.Notify.Webhook);
        Assert.Equal(config.Notify.Events, roundTrip.Notify.Events);
        Assert.Equal(config.Agent, roundTrip.Agent);
        Assert.Equal(config.Log, roundTrip.Log);
    }

    [Fact]
    public void Defaults_validate()
    {
        new MecmonConfig().Validate();
    }

    [Fact]
    public void Validation_rejects_invalid_values_and_non_loopback_without_token()
    {
        var exception = Assert.Throws<ConfigValidationException>(() => new MecmonConfig
        {
            Device = new DeviceConfig
            {
                Transport = DeviceTransportMode.Serial,
                VendorId = "zzzz",
                ProductId = "",
                SampleIntervalSeconds = 0,
                DiscoveryIntervalSeconds = 0,
            },
            Shutdown = new ShutdownPolicyOptions
            {
                OnBatteryGraceSeconds = -1,
                OnBatteryLowSeconds = -2,
                UpsOutputDelayMinutes = 10,
            },
            History = new HistoryOptions { MaxSizeMb = 51, BatchCommitSeconds = 0 },
            Api = new ApiConfig
            {
                Http = new HttpApiConfig { Enabled = true, Listen = "0.0.0.0:8080" },
                Token = null,
            },
            Agent = new AgentConfig { Enabled = true, Listen = "not-an-endpoint" },
        }.Validate());

        var errors = string.Join("; ", exception.Errors);
        Assert.Contains("device.transport", errors, StringComparison.Ordinal);
        Assert.Contains("device.vendorId", errors, StringComparison.Ordinal);
        Assert.Contains("device.productId", errors, StringComparison.Ordinal);
        Assert.Contains("device.serialPort", errors, StringComparison.Ordinal);
        Assert.Contains("device.sampleIntervalSeconds", errors, StringComparison.Ordinal);
        Assert.Contains("device.discoveryIntervalSeconds", errors, StringComparison.Ordinal);
        Assert.Contains("shutdown.upsOutputDelayMinutes", errors, StringComparison.Ordinal);
        Assert.Contains("history.maxSizeMb", errors, StringComparison.Ordinal);
        Assert.Contains("history.batchCommitSeconds", errors, StringComparison.Ordinal);
        Assert.Contains("api.token", errors, StringComparison.Ordinal);
        Assert.Contains("agent.listen", errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Log_forwarding_validation_reports_errors()
    {
        var exception = Assert.Throws<ConfigValidationException>(() => new MecmonConfig
        {
            Log = new LogConfig
            {
                Syslog = new SyslogConfig { Enabled = true, Host = "", Port = 0 },
                WindowsEventLog = new WindowsEventLogConfig { Enabled = true, Source = "" },
                OpenTelemetry = new OpenTelemetryConfig { Enabled = true, Endpoint = "ftp://example.com/logs" },
            },
        }.Validate());

        var errors = string.Join("; ", exception.Errors);
        Assert.Contains("log.syslog.host", errors, StringComparison.Ordinal);
        Assert.Contains("log.syslog.port", errors, StringComparison.Ordinal);
        Assert.Contains("log.windowsEventLog.source", errors, StringComparison.Ordinal);
        Assert.Contains("log.openTelemetry.endpoint", errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_loopback_api_with_token_is_valid()
    {
        var config = new MecmonConfig
        {
            Api = new ApiConfig
            {
                Http = new HttpApiConfig { Enabled = true, Listen = "192.168.1.10:8080" },
                Token = "secret",
            },
        };

        config.Validate();
    }

    [Fact]
    public void Smtp_and_api_endpoint_validation_reports_errors()
    {
        var exception = Assert.Throws<ConfigValidationException>(() => new MecmonConfig
        {
            Api = new ApiConfig
            {
                Http = new HttpApiConfig { Enabled = true, Listen = "nope" },
                UnixSocket = " ",
            },
            Notify = new NotifyConfig
            {
                Smtp = new SmtpConfig
                {
                    Host = "",
                    Port = 0,
                    From = "",
                    To = [" "],
                },
                Events = [""],
            },
        }.Validate());

        var errors = string.Join("; ", exception.Errors);
        Assert.Contains("api.http.listen", errors, StringComparison.Ordinal);
        Assert.Contains("api.unixSocket", errors, StringComparison.Ordinal);
        Assert.Contains("notify.smtp.host", errors, StringComparison.Ordinal);
        Assert.Contains("notify.smtp.port", errors, StringComparison.Ordinal);
        Assert.Contains("notify.smtp.from", errors, StringComparison.Ordinal);
        Assert.Contains("notify.smtp.to", errors, StringComparison.Ordinal);
        Assert.Contains("notify.events", errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Notify_rejects_unknown_events_and_invalid_webhook_urls()
    {
        var exception = Assert.Throws<ConfigValidationException>(() => new MecmonConfig
        {
            Notify = new NotifyConfig
            {
                Events = ["not_a_real_event"],
                Webhook = "ftp://example.com/hook",
            },
        }.Validate());

        var errors = string.Join("; ", exception.Errors);
        Assert.Contains("notify.events contains unknown event 'not_a_real_event'", errors, StringComparison.Ordinal);
        Assert.Contains("notify.webhook must be an absolute http or https URL", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"shutdown\":{\"upsOutput\":\"bogus\"}}")]
    public void Deserialize_rejects_empty_invalid_or_null_json(string json)
    {
        Assert.Throws<ConfigLoadException>(() => ConfigJson.Deserialize(json));
    }

    [Fact]
    public void LoadFile_reports_missing_files_and_round_trips_files()
    {
        var directory = Path.Combine(Path.GetTempPath(), FormattableString.Invariant($"mecmon-config-test-{Guid.NewGuid():N}"));
        _ = Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "mecmon.json");
            Assert.Throws<ConfigLoadException>(() => ConfigJson.LoadFile(path));

            var expected = new MecmonConfig { Device = new DeviceConfig { Transport = DeviceTransportMode.Fake } };
            File.WriteAllText(path, ConfigJson.Serialize(expected));
            var loaded = ConfigJson.LoadFile(path);

            Assert.Equal(expected.Device, loaded.Device);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Serialize_rejects_null_config()
    {
        Assert.Throws<ArgumentNullException>(() => ConfigJson.Serialize(null!));
    }
}
