using System.Text.Json.Serialization;
using Mecmon.Core;
using Mecmon.Storage;

namespace Mecmon.Api;

public sealed record HealthResponse(string Status);

public sealed record ApiErrorResponse(string Error, string[]? Errors = null);

public sealed record ApiDeviceIdentity(string? Model, string? Firmware, string? Serial, string? Manufacturer);

public sealed record ApiDelayOption(string Id, double Seconds);

public sealed record ApiDeviceCapabilities(
    string[] Measurements,
    string[] Commands,
    ApiDelayOption[] OutputOffDelays,
    bool CanCancelOutputOff);

public sealed record ApiDeviceInfo(
    string Path,
    string DriverId,
    string DriverDisplayName,
    string ProtocolFamily,
    string DocumentationUri,
    ApiDeviceIdentity Identity,
    ApiDeviceCapabilities Capabilities);

public sealed record ApiFlags(
    bool OnBattery,
    bool BatteryLow,
    bool AvrActive,
    bool Fault,
    bool LineInteractive,
    bool SelfTest,
    bool ShutdownActive,
    bool BeeperEnabled)
{
    public static ApiFlags From(UpsFlags flags) => new(
        flags.HasFlag(UpsFlags.OnBattery),
        flags.HasFlag(UpsFlags.BatteryLow),
        flags.HasFlag(UpsFlags.AvrActive),
        flags.HasFlag(UpsFlags.Fault),
        flags.HasFlag(UpsFlags.LineInteractive),
        flags.HasFlag(UpsFlags.SelfTest),
        flags.HasFlag(UpsFlags.ShutdownActive),
        flags.HasFlag(UpsFlags.BeeperEnabled));
}

public sealed record ApiSnapshot(
    DateTimeOffset Timestamp,
    double? InputVoltage,
    double? InputFaultVoltage,
    double? OutputVoltage,
    int? LoadPercent,
    double? FrequencyHz,
    double? BatteryVoltage,
    double? TemperatureC,
    double? BatteryChargePercent,
    double? RuntimeRemainingSeconds,
    ApiFlags Flags,
    string[] StatusTokens);

public sealed record ApiPolicyStatus(
    string State,
    DateTimeOffset StateSince,
    DateTimeOffset? OutageStartedAt,
    DateTimeOffset? ShutdownDeadline,
    DateTimeOffset? ShutdownScheduledAt,
    bool ShutdownCommitted);

public sealed record ApiStatusResponse(
    DateTimeOffset Timestamp,
    bool Connected,
    ApiDeviceInfo? Device,
    ApiSnapshot? Sample,
    bool Stale,
    string? LastError,
    ApiPolicyStatus Policy);

public sealed record ApiHistorySample(
    DateTimeOffset Timestamp,
    double? InputVoltage,
    double? InputFaultVoltage,
    double? OutputVoltage,
    int? LoadPercent,
    double? FrequencyHz,
    double? BatteryVoltage,
    double? TemperatureC,
    ApiFlags Flags,
    int SampleCount);

public sealed record ApiHistoryResponse(
    DateTimeOffset From,
    DateTimeOffset To,
    double? StepSeconds,
    ApiHistorySample[] Samples);

public sealed record ApiHistoryEvent(long Id, DateTimeOffset Timestamp, string Kind, string? Detail);

public sealed record ApiHistoryEventsResponse(
    DateTimeOffset From,
    DateTimeOffset To,
    long Total,
    int Offset,
    int Limit,
    bool HasMore,
    ApiHistoryEvent[] Events);

public sealed record ApiHistoryStatsResponse(
    bool Enabled,
    double SampleIntervalSeconds,
    double BytesPerRow,
    double RowsPerDay,
    double DataBytesPerDay,
    double MaxDays,
    int MaxSizeMb,
    int? ConfiguredRetentionDays,
    double EffectiveRetentionDays,
    long CurrentSizeBytes,
    long SampleCount,
    DateTimeOffset? OldestSample,
    DateTimeOffset? NewestSample,
    long EventCount);

public sealed record ApiEvent(
    DateTimeOffset Timestamp,
    string Kind,
    string? Detail,
    double? DurationSeconds);

public sealed record ApiCommandRequest(string? Id, int? Minutes);

public sealed record ApiCommandResponse(string Id, string Status, string? Reason);

public sealed record ApiTestNotificationRequest(string? Channel);

public sealed record ApiNotificationChannelResult(string Channel, bool Success, string? Error);

public sealed record ApiTestNotificationResponse(bool Ok, string? Error, ApiNotificationChannelResult[] Results);

public sealed record ApiAgentInfo(string Id, string Host, string? Name, string? Fingerprint);

public sealed record ApiAgentsResponse(ApiAgentInfo[] Agents);

public static class ApiMapping
{
    public static ApiDeviceInfo ToDeviceInfo(DeviceSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var driver = session.Driver;
        var identity = driver.Identity;
        var capabilities = driver.Capabilities;
        var info = session.Factory.Info;

        return new ApiDeviceInfo(
            session.Device.Path,
            session.Factory.DriverId,
            info.DisplayName,
            info.ProtocolFamily,
            info.DocumentationUri.ToString(),
            new ApiDeviceIdentity(
                identity.Model,
                identity.Firmware,
                identity.Serial,
                identity.Manufacturer),
            new ApiDeviceCapabilities(
                Array.ConvertAll([.. capabilities.Measurements], static value => MeasurementName(value)),
                Array.ConvertAll([.. capabilities.Commands], static value => CommandName(value)),
                Array.ConvertAll([.. capabilities.OutputOffDelays], static delay => new ApiDelayOption(delay.Id, delay.Delay.TotalSeconds)),
                capabilities.CanCancelOutputOff));
    }

    public static ApiSnapshot ToSnapshot(UpsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new ApiSnapshot(
            snapshot.Timestamp,
            snapshot.InputVoltage,
            snapshot.InputFaultVoltage,
            snapshot.OutputVoltage,
            snapshot.LoadPercent,
            snapshot.FrequencyHz,
            snapshot.BatteryVoltage,
            snapshot.TemperatureC,
            snapshot.BatteryChargePercent,
            snapshot.RuntimeRemaining?.TotalSeconds,
            ApiFlags.From(snapshot.Flags),
            [.. snapshot.StatusTokens]);
    }

    public static ApiHistorySample ToHistorySample(HistorySample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return new ApiHistorySample(
            sample.Timestamp,
            sample.InputVoltage,
            sample.InputFaultVoltage,
            sample.OutputVoltage,
            sample.LoadPercent,
            sample.FrequencyHz,
            sample.BatteryVoltage,
            sample.TemperatureC,
            ApiFlags.From(sample.Flags),
            1);
    }

    public static ApiEvent ToEvent(PolicyEvent policyEvent)
    {
        ArgumentNullException.ThrowIfNull(policyEvent);
        return new ApiEvent(
            policyEvent.Timestamp,
            policyEvent.Kind.WireName(),
            policyEvent.Detail,
            policyEvent.Duration?.TotalSeconds);
    }

    public static string PolicyStateName(PolicyState state) => state switch
    {
        PolicyState.OnMains => "onMains",
        PolicyState.OnBattery => "onBattery",
        PolicyState.ShuttingDown => "shuttingDown",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown policy state."),
    };

    public static string MeasurementName(UpsMeasurement measurement) => measurement switch
    {
        UpsMeasurement.InputVoltage => "inputVoltage",
        UpsMeasurement.InputFaultVoltage => "inputFaultVoltage",
        UpsMeasurement.OutputVoltage => "outputVoltage",
        UpsMeasurement.LoadPercent => "loadPercent",
        UpsMeasurement.FrequencyHz => "frequencyHz",
        UpsMeasurement.BatteryVoltage => "batteryVoltage",
        UpsMeasurement.TemperatureC => "temperatureC",
        UpsMeasurement.BatteryChargePercent => "batteryChargePercent",
        UpsMeasurement.RuntimeRemaining => "runtimeRemaining",
        _ => throw new ArgumentOutOfRangeException(nameof(measurement), measurement, "Unknown measurement."),
    };

    public static string CommandName(UpsCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return command.Kind switch
        {
            UpsCommandKind.BatteryTestQuick => "battery_test_10s",
            UpsCommandKind.BatteryTestTimed => "battery_test_minutes",
            UpsCommandKind.BatteryTestDeep => "battery_low_voltage_test",
            UpsCommandKind.CancelTest => "cancel_test",
            UpsCommandKind.ToggleBeeper => "switch_buzzer",
            UpsCommandKind.OutputOff => "shutdown_os_and_ups",
            UpsCommandKind.CancelOutputOff => "cancel_shutdown",
            _ => throw new ArgumentOutOfRangeException(nameof(command), command.Kind, "Unknown command."),
        };
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(ApiErrorResponse))]
[JsonSerializable(typeof(ApiStatusResponse))]
[JsonSerializable(typeof(ApiDeviceInfo))]
[JsonSerializable(typeof(ApiDeviceIdentity))]
[JsonSerializable(typeof(ApiDeviceCapabilities))]
[JsonSerializable(typeof(ApiDelayOption))]
[JsonSerializable(typeof(ApiSnapshot))]
[JsonSerializable(typeof(ApiFlags))]
[JsonSerializable(typeof(ApiPolicyStatus))]
[JsonSerializable(typeof(ApiHistoryResponse))]
[JsonSerializable(typeof(ApiHistorySample))]
[JsonSerializable(typeof(ApiHistoryEvent))]
[JsonSerializable(typeof(ApiHistoryEventsResponse))]
[JsonSerializable(typeof(ApiHistoryStatsResponse))]
[JsonSerializable(typeof(ApiCommandRequest))]
[JsonSerializable(typeof(ApiCommandResponse))]
[JsonSerializable(typeof(ApiTestNotificationRequest))]
[JsonSerializable(typeof(ApiNotificationChannelResult))]
[JsonSerializable(typeof(ApiTestNotificationResponse))]
[JsonSerializable(typeof(ApiEvent))]
[JsonSerializable(typeof(ApiAgentsResponse))]
[JsonSerializable(typeof(ApiAgentInfo))]
[JsonSerializable(typeof(MecmonConfig))]
internal sealed partial class ApiJsonContext : JsonSerializerContext
{
}
