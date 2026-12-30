using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mecmon.Core;

public enum DeviceTransportMode
{
    [JsonStringEnumMemberName("auto")]
    Auto,

    [JsonStringEnumMemberName("usb")]
    Usb,

    [JsonStringEnumMemberName("serial")]
    Serial,

    [JsonStringEnumMemberName("fake")]
    Fake,
}

public enum LogLevel
{
    [JsonStringEnumMemberName("debug")]
    Debug,

    [JsonStringEnumMemberName("info")]
    Info,

    [JsonStringEnumMemberName("warning")]
    Warning,

    [JsonStringEnumMemberName("error")]
    Error,
}

public sealed record DeviceConfig
{
    public DeviceTransportMode Transport { get; init; } = DeviceTransportMode.Auto;

    public string VendorId { get; init; } = "0001";

    public string ProductId { get; init; } = "0000";

    public string? SerialPort { get; init; }

    public int SampleIntervalSeconds { get; init; } = 2;

    public int DiscoveryIntervalSeconds { get; init; } = 5;
}

public sealed record HttpApiConfig
{
    public bool Enabled { get; init; }

    public string Listen { get; init; } = "127.0.0.1:8080";
}

public sealed record ApiConfig
{
    public HttpApiConfig Http { get; init; } = new();

    public string? UnixSocket { get; init; } = "/run/mecmon.sock";

    public string? Token { get; init; }
}

public sealed record SmtpConfig
{
    public string? Host { get; init; }

    public int Port { get; init; } = 587;

    public bool UseTls { get; init; } = true;

    public string? Username { get; init; }

    public string? Password { get; init; }

    public string? From { get; init; }

    public string[] To { get; init; } = [];
}

public sealed record NotifyConfig
{
    public bool Desktop { get; init; } = true;

    public SmtpConfig? Smtp { get; init; }

    public string? Webhook { get; init; }

    public string[] Events { get; init; } = [];
}

public sealed record AgentConfig
{
    public bool Enabled { get; init; }

    public string Listen { get; init; } = "0.0.0.0:9443";
}

public enum SyslogProtocol
{
    [JsonStringEnumMemberName("udp")]
    Udp,

    [JsonStringEnumMemberName("tcp")]
    Tcp,
}

public sealed record SyslogConfig
{
    public bool Enabled { get; init; }

    public string Host { get; init; } = "127.0.0.1";

    public int Port { get; init; } = 514;

    public SyslogProtocol Protocol { get; init; } = SyslogProtocol.Udp;
}

public sealed record WindowsEventLogConfig
{
    public bool Enabled { get; init; }

    public string Source { get; init; } = "mecmon";
}

public sealed record OpenTelemetryConfig
{
    public bool Enabled { get; init; }

    public string Endpoint { get; init; } = "http://127.0.0.1:4318/v1/logs";
}

public sealed record LogConfig
{
    public LogLevel Level { get; init; } = LogLevel.Info;

    public SyslogConfig? Syslog { get; init; }

    public WindowsEventLogConfig? WindowsEventLog { get; init; }

    public OpenTelemetryConfig? OpenTelemetry { get; init; }
}

public sealed record MecmonConfig
{
    public DeviceConfig Device { get; init; } = new();

    public ShutdownPolicyOptions Shutdown { get; init; } = new();

    public HistoryOptions History { get; init; } = new();

    public ApiConfig Api { get; init; } = new();

    public NotifyConfig Notify { get; init; } = new();

    public AgentConfig Agent { get; init; } = new();

    public LogConfig Log { get; init; } = new();

    public void Validate()
    {
        var errors = new List<string>();
        ValidateDevice(Device, errors);
        ValidateShutdown(Shutdown, errors);
        ValidateHistory(History, errors);
        ValidateApi(Api, errors);
        ValidateNotify(Notify, errors);
        ValidateAgent(Agent, errors);
        ValidateLog(Log, errors);

        if (errors.Count > 0)
        {
            throw new ConfigValidationException(errors);
        }
    }

    private static void ValidateDevice(DeviceConfig device, List<string> errors)
    {
        if (!Enum.IsDefined(device.Transport))
        {
            errors.Add("device.transport must be auto, usb, serial or fake.");
        }

        if (!ushort.TryParse(device.VendorId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            errors.Add("device.vendorId must be a hexadecimal USB vendor id.");
        }

        if (!ushort.TryParse(device.ProductId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            errors.Add("device.productId must be a hexadecimal USB product id.");
        }

        if (device.Transport == DeviceTransportMode.Serial && string.IsNullOrWhiteSpace(device.SerialPort))
        {
            errors.Add("device.serialPort is required when device.transport is serial.");
        }

        if (device.SampleIntervalSeconds < 1)
        {
            errors.Add("device.sampleIntervalSeconds must be at least 1.");
        }

        if (device.DiscoveryIntervalSeconds < 1)
        {
            errors.Add("device.discoveryIntervalSeconds must be at least 1.");
        }
    }

    private static void ValidateShutdown(ShutdownPolicyOptions shutdown, List<string> errors)
    {
        if (shutdown.OnBatteryGraceSeconds < 0)
        {
            errors.Add("shutdown.onBatteryGraceSeconds must not be negative.");
        }

        if (shutdown.OnBatteryLowSeconds < 0)
        {
            errors.Add("shutdown.onBatteryLowSeconds must not be negative.");
        }

        if (shutdown.UpsOutput is not (UpsOutputMode.Off or UpsOutputMode.StayOff))
        {
            errors.Add("shutdown.upsOutput must be off or stayOff.");
        }

        if (shutdown.UpsOutputDelayMinutes is < 1 or > 9)
        {
            errors.Add("shutdown.upsOutputDelayMinutes must be between 1 and 9.");
        }
    }

    private static void ValidateHistory(HistoryOptions history, List<string> errors)
    {
        if (history.MaxSizeMb is < 1 or > HistoryOptions.MaxAllowedSizeMb)
        {
            errors.Add("history.maxSizeMb must be between 1 and 50.");
        }

        if (history.RetentionDays is <= 0)
        {
            errors.Add("history.retentionDays must be positive when set.");
        }

        if (history.BatchCommitSeconds < 1)
        {
            errors.Add("history.batchCommitSeconds must be at least 1 second.");
        }
    }

    private static void ValidateApi(ApiConfig api, List<string> errors)
    {
        if (!IPEndPoint.TryParse(api.Http.Listen, out var endpoint) || endpoint.Port <= 0)
        {
            errors.Add("api.http.listen must be an IP address and port.");
        }
        else if (!IPAddress.IsLoopback(endpoint.Address) && string.IsNullOrWhiteSpace(api.Token))
        {
            errors.Add("api.token is required when api.http.listen is not loopback.");
        }

        if (api.UnixSocket is not null && string.IsNullOrWhiteSpace(api.UnixSocket))
        {
            errors.Add("api.unixSocket must not be blank.");
        }
    }

    private static void ValidateLog(LogConfig log, List<string> errors)
    {
        if (!Enum.IsDefined(log.Level))
        {
            errors.Add("log.level must be debug, info, warning or error.");
        }

        if (log.Syslog is { Enabled: true } syslog)
        {
            if (string.IsNullOrWhiteSpace(syslog.Host))
            {
                errors.Add("log.syslog.host is required when log.syslog is enabled.");
            }

            if (syslog.Port is < 1 or > 65535)
            {
                errors.Add("log.syslog.port must be between 1 and 65535.");
            }

            if (!Enum.IsDefined(syslog.Protocol))
            {
                errors.Add("log.syslog.protocol must be udp or tcp.");
            }
        }

        if (log.WindowsEventLog is { Enabled: true } eventLog && string.IsNullOrWhiteSpace(eventLog.Source))
        {
            errors.Add("log.windowsEventLog.source is required when log.windowsEventLog is enabled.");
        }

        if (log.OpenTelemetry is { Enabled: true } openTelemetry)
        {
            if (string.IsNullOrWhiteSpace(openTelemetry.Endpoint) ||
                !Uri.TryCreate(openTelemetry.Endpoint, UriKind.Absolute, out var endpoint) ||
                (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
            {
                errors.Add("log.openTelemetry.endpoint must be an absolute http or https URL.");
            }
        }
    }

    private static void ValidateNotify(NotifyConfig notify, List<string> errors)
    {
        if (notify.Smtp is { } smtp)
        {
            if (string.IsNullOrWhiteSpace(smtp.Host))
            {
                errors.Add("notify.smtp.host is required when notify.smtp is configured.");
            }

            if (smtp.Port is < 1 or > 65535)
            {
                errors.Add("notify.smtp.port must be between 1 and 65535.");
            }

            if (string.IsNullOrWhiteSpace(smtp.From))
            {
                errors.Add("notify.smtp.from is required when notify.smtp is configured.");
            }

            if (smtp.To.Length == 0 || smtp.To.Any(string.IsNullOrWhiteSpace))
            {
                errors.Add("notify.smtp.to must contain at least one non-blank recipient.");
            }
        }

        if (notify.Webhook is not null)
        {
            if (string.IsNullOrWhiteSpace(notify.Webhook))
            {
                errors.Add("notify.webhook must not be blank when set.");
            }
            else if (!Uri.TryCreate(notify.Webhook, UriKind.Absolute, out var webhookUri) ||
                     (webhookUri.Scheme != Uri.UriSchemeHttp && webhookUri.Scheme != Uri.UriSchemeHttps))
            {
                errors.Add("notify.webhook must be an absolute http or https URL.");
            }
        }

        for (var i = 0; i < notify.Events.Length; i++)
        {
            var eventName = notify.Events[i];
            if (string.IsNullOrWhiteSpace(eventName))
            {
                errors.Add("notify.events must not contain blank event names.");
            }
            else if (!PolicyEventKindExtensions.IsWireName(eventName))
            {
                errors.Add(FormattableString.Invariant($"notify.events contains unknown event '{eventName}'."));
            }
        }
    }

    private static void ValidateAgent(AgentConfig agent, List<string> errors)
    {
        if (agent.Enabled)
        {
            if (!IPEndPoint.TryParse(agent.Listen, out var endpoint) || endpoint.Port <= 0)
            {
                errors.Add("agent.listen must be an IP address and port.");
            }
        }
    }
}

public sealed class ConfigValidationException : Exception
{
    public ConfigValidationException(IReadOnlyList<string> errors)
        : base(BuildMessage(errors))
    {
        ArgumentNullException.ThrowIfNull(errors);
        Errors = errors.ToArray();
    }

    public IReadOnlyList<string> Errors { get; }

    private static string BuildMessage(IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return "Invalid configuration: " + string.Join("; ", errors);
    }
}

public sealed class ConfigLoadException : Exception
{
    public ConfigLoadException()
    {
    }

    public ConfigLoadException(string message)
        : base(message)
    {
    }

    public ConfigLoadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(MecmonConfig))]
internal sealed partial class MecmonConfigJsonContext : JsonSerializerContext
{
}

public static class ConfigJson
{
    public static MecmonConfig Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ConfigLoadException("Configuration JSON is empty.");
        }

        try
        {
            var config = JsonSerializer.Deserialize(json, MecmonConfigJsonContext.Default.MecmonConfig);
            if (config is null)
            {
                throw new ConfigLoadException("Configuration JSON is empty.");
            }

            config.Validate();
            return config;
        }
        catch (JsonException ex)
        {
            throw new ConfigLoadException(
                FormattableString.Invariant($"Configuration JSON is invalid: {ex.Message}"),
                ex);
        }
    }

    public static string Serialize(MecmonConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        return JsonSerializer.Serialize(config, MecmonConfigJsonContext.Default.MecmonConfig);
    }

    public static MecmonConfig LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConfigLoadException(
                FormattableString.Invariant($"Cannot read configuration '{path}': {ex.Message}"),
                ex);
        }

        return Deserialize(json);
    }
}
