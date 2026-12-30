using System.Text.Json.Serialization;
using Mecmon.Core;

namespace Mecmon.Ui;

public sealed record UiDeviceIdentity(string? Model, string? Firmware, string? Serial, string? Manufacturer);

public sealed record UiDeviceInfo(
    string Path,
    string DriverId,
    string DriverDisplayName,
    UiDeviceIdentity Identity);

public sealed record UiFlags(
    bool OnBattery,
    bool BatteryLow,
    bool AvrActive,
    bool Fault,
    bool LineInteractive,
    bool SelfTest,
    bool ShutdownActive,
    bool BeeperEnabled);

public sealed record UiSnapshot(
    DateTimeOffset Timestamp,
    double? InputVoltage,
    double? InputFaultVoltage,
    double? OutputVoltage,
    int? LoadPercent,
    double? FrequencyHz,
    double? BatteryVoltage,
    double? TemperatureC,
    UiFlags Flags,
    string[] StatusTokens);

public sealed record UiPolicyStatus(
    string State,
    DateTimeOffset StateSince,
    DateTimeOffset? OutageStartedAt,
    DateTimeOffset? ShutdownDeadline,
    DateTimeOffset? ShutdownScheduledAt,
    bool ShutdownCommitted);

public sealed record UiStatus(
    DateTimeOffset Timestamp,
    bool Connected,
    UiDeviceInfo? Device,
    UiSnapshot? Sample,
    bool Stale,
    string? LastError,
    UiPolicyStatus Policy);

public sealed record UiHistorySample(
    DateTimeOffset Timestamp,
    double? InputVoltage,
    double? InputFaultVoltage,
    double? OutputVoltage,
    int? LoadPercent,
    double? FrequencyHz,
    double? BatteryVoltage,
    double? TemperatureC,
    UiFlags Flags,
    int SampleCount);

public sealed record UiHistoryResponse(
    DateTimeOffset From,
    DateTimeOffset To,
    double? StepSeconds,
    UiHistorySample[] Samples);

public sealed record UiHistoryEvent(long Id, DateTimeOffset Timestamp, string Kind, string? Detail);

public sealed record UiHistoryEventsResponse(
    DateTimeOffset From,
    DateTimeOffset To,
    long Total,
    int Offset,
    int Limit,
    bool HasMore,
    UiHistoryEvent[] Events);

public sealed record UiEventQuery(
    DateTimeOffset From,
    DateTimeOffset To,
    string? Search,
    string? Severity,
    string? Module,
    string SortBy,
    bool Descending,
    int Offset,
    int Limit);

public sealed record UiEventPage(UiHistoryEvent[] Events, long Total, int Offset, int Limit, bool HasMore);

public sealed record UiLogExportRow(string Time, string Severity, string Module, string Description);

public sealed record UiHistoryStats(
    bool Enabled,
    double SampleIntervalSeconds,
    double BytesPerRow,
    double MaxDays,
    int MaxSizeMb,
    int? ConfiguredRetentionDays,
    double EffectiveRetentionDays,
    long CurrentSizeBytes,
    long SampleCount,
    DateTimeOffset? OldestSample,
    DateTimeOffset? NewestSample,
    long EventCount);

public sealed record UiCommandRequest(string? Id, int? Minutes);

public sealed record UiCommandResponse(string Id, string Status, string? Reason);

public sealed record UiTestNotificationRequest(string? Channel);

public sealed record UiNotificationChannelResult(string Channel, bool Success, string? Error);

public sealed record UiTestNotificationResponse(bool Ok, string? Error, UiNotificationChannelResult[] Results);

public sealed record UiEvent(DateTimeOffset Timestamp, string Kind, string? Detail, double? DurationSeconds);

public sealed record UiErrorResponse(string Error, string[]? Errors = null);

public sealed class UiApiException : Exception
{
    public UiApiException()
    {
    }

    public UiApiException(string message)
        : base(message)
    {
    }

    public UiApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(UiStatus))]
[JsonSerializable(typeof(UiDeviceInfo))]
[JsonSerializable(typeof(UiDeviceIdentity))]
[JsonSerializable(typeof(UiSnapshot))]
[JsonSerializable(typeof(UiFlags))]
[JsonSerializable(typeof(UiPolicyStatus))]
[JsonSerializable(typeof(UiHistoryResponse))]
[JsonSerializable(typeof(UiHistorySample))]
[JsonSerializable(typeof(UiHistoryEvent))]
[JsonSerializable(typeof(UiHistoryEventsResponse))]
[JsonSerializable(typeof(UiLogExportRow[]))]
[JsonSerializable(typeof(UiHistoryStats))]
[JsonSerializable(typeof(UiCommandRequest))]
[JsonSerializable(typeof(UiCommandResponse))]
[JsonSerializable(typeof(UiTestNotificationRequest))]
[JsonSerializable(typeof(UiNotificationChannelResult))]
[JsonSerializable(typeof(UiTestNotificationResponse))]
[JsonSerializable(typeof(UiEvent))]
[JsonSerializable(typeof(UiErrorResponse))]
internal sealed partial class UiJsonContext : JsonSerializerContext
{
}
