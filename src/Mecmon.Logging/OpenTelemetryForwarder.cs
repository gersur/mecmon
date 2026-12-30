using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Mecmon.Core;

namespace Mecmon.Logging;

public static class OpenTelemetryForwarder
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task SendAsync(OpenTelemetryConfig config, LogEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(entry);

        var payload = BuildPayload(entry);
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync(config.Endpoint, content, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(FormattableString.Invariant(
                $"OpenTelemetry endpoint returned HTTP {(int)response.StatusCode}."));
        }
    }

    public static string BuildPayload(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var unixNanos = entry.Timestamp.ToUnixTimeMilliseconds() * 1_000_000L;
        var severityNumber = entry.Severity switch
        {
            "Critical" => 17,
            "Warning" => 13,
            _ => 9,
        };

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("resourceLogs");
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WritePropertyName("resource");
            writer.WriteStartObject();
            writer.WritePropertyName("attributes");
            writer.WriteStartArray();
            WriteAttribute(writer, "service.name", "mecmon");
            WriteAttribute(writer, "host.name", Environment.MachineName);
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WritePropertyName("scopeLogs");
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WritePropertyName("scope");
            writer.WriteStartObject();
            writer.WriteString("name", "mecmon");
            writer.WriteEndObject();
            writer.WritePropertyName("logRecords");
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WriteString("timeUnixNano", unixNanos.ToString(CultureInfo.InvariantCulture));
            writer.WriteString("observedTimeUnixNano", unixNanos.ToString(CultureInfo.InvariantCulture));
            writer.WriteNumber("severityNumber", severityNumber);
            writer.WriteString("severityText", entry.Severity);
            writer.WritePropertyName("body");
            writer.WriteStartObject();
            writer.WriteString("stringValue", entry.Message);
            writer.WriteEndObject();
            writer.WritePropertyName("attributes");
            writer.WriteStartArray();
            WriteAttribute(writer, "event.kind", entry.Kind);
            WriteAttribute(writer, "log.module", entry.Module);
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteAttribute(Utf8JsonWriter writer, string key, string value)
    {
        writer.WriteStartObject();
        writer.WriteString("key", key);
        writer.WritePropertyName("value");
        writer.WriteStartObject();
        writer.WriteString("stringValue", value);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}
