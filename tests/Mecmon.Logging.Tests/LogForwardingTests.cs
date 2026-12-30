using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Mecmon.Core;
using Mecmon.Logging;

namespace Mecmon.Logging.Tests;

public sealed class LogForwardingTests
{
    [Fact]
    public async Task Syslog_udp_forwards_rfc5424_frame()
    {
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)listener.Client.LocalEndPoint!).Port;
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var service = new LogForwardingService(new LogConfig
        {
            Syslog = new SyslogConfig { Enabled = true, Host = "127.0.0.1", Port = port, Protocol = SyslogProtocol.Udp },
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var run = service.RunAsync(cts.Token);

        service.Enqueue(new LogEntry(timestamp, "power_lost", "Critical", "Power", "Mains power lost: mains"));

        var result = await listener.ReceiveAsync(cts.Token);
        var line = Encoding.UTF8.GetString(result.Buffer);
        Assert.StartsWith("<130>1 2026-01-02T03:04:05.000Z ", line, StringComparison.Ordinal);
        Assert.Contains(" mecmon - power_lost - Mains power lost: mains", line, StringComparison.Ordinal);

        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Syslog_tcp_uses_octet_count_framing()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var lengthBytes = new List<byte>();
            var buffer = new byte[1];
            while (true)
            {
                var read = await stream.ReadAsync(buffer);
                if (read == 0 || buffer[0] == (byte)' ')
                {
                    break;
                }

                lengthBytes.Add(buffer[0]);
            }

            var length = int.Parse(Encoding.ASCII.GetString([.. lengthBytes]), System.Globalization.CultureInfo.InvariantCulture);
            var payload = new byte[length];
            await stream.ReadExactlyAsync(payload);
            return Encoding.UTF8.GetString(payload);
        });

        try
        {
            var service = new LogForwardingService(new LogConfig
            {
                Syslog = new SyslogConfig { Enabled = true, Host = "127.0.0.1", Port = port, Protocol = SyslogProtocol.Tcp },
            });
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var run = service.RunAsync(cts.Token);
            service.Enqueue(new LogEntry(
                new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
                "config_changed",
                "Warning",
                "Config",
                "Configuration changed"));
            var frame = await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.StartsWith("<132>1 ", frame, StringComparison.Ordinal);
            Assert.Contains("mecmon - config_changed - Configuration changed", frame, StringComparison.Ordinal);
            await cts.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task OpenTelemetry_forwards_otlp_json_log_record()
    {
        await using var server = new FakeHttpServer(200);
        var service = new LogForwardingService(new LogConfig
        {
            OpenTelemetry = new OpenTelemetryConfig
            {
                Enabled = true,
                Endpoint = FormattableString.Invariant($"http://127.0.0.1:{server.Port}/v1/logs"),
            },
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var run = service.RunAsync(cts.Token);

        service.Enqueue(new LogEntry(
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            "command_executed",
            "Info",
            "Control",
            "Command executed: battery_test_10s: ok"));

        await server.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("POST /v1/logs HTTP/1.1", server.RequestLine);
        Assert.Contains("application/json", server.ContentType, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(server.Body);
        using var document = JsonDocument.Parse(server.Body);
        var record = document.RootElement
            .GetProperty("resourceLogs")[0]
            .GetProperty("scopeLogs")[0]
            .GetProperty("logRecords")[0];
        Assert.Equal(9, record.GetProperty("severityNumber").GetInt32());
        Assert.Equal("Info", record.GetProperty("severityText").GetString());
        Assert.Contains("battery_test_10s", record.GetProperty("body").GetProperty("stringValue").GetString(), StringComparison.Ordinal);
        var attributes = record.GetProperty("attributes");
        Assert.Contains("event.kind", attributes.EnumerateArray().Select(item => item.GetProperty("key").GetString()));
        Assert.Contains("log.module", attributes.EnumerateArray().Select(item => item.GetProperty("key").GetString()));

        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Disabled_forwarders_are_not_enqueued()
    {
        var service = new LogForwardingService(new LogConfig());
        service.Enqueue(new LogEntry(DateTimeOffset.UtcNow, "power_lost", "Warning", "Power", "test"));
    }

    private sealed class FakeHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly int _statusCode;
        private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(15));

        public FakeHttpServer(int statusCode)
        {
            _statusCode = statusCode;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Completion = Task.Run(() => RunAsync(_cts.Token));
        }

        public int Port { get; }

        public string? RequestLine { get; private set; }

        public string? ContentType { get; private set; }

        public string? Body { get; private set; }

        public Task Completion { get; }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            try
            {
                await Completion;
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException)
            {
            }
            catch (IOException)
            {
            }

            _cts.Dispose();
            _listener.Stop();
        }

        private async Task RunAsync(CancellationToken ct)
        {
            using var client = await _listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            var headerBytes = new List<byte>();
            var buffer = new byte[1];
            while (headerBytes.Count < 64 * 1024)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read == 0)
                {
                    return;
                }

                headerBytes.Add(buffer[0]);
                var count = headerBytes.Count;
                if (count >= 4 &&
                    headerBytes[count - 4] == '\r' &&
                    headerBytes[count - 3] == '\n' &&
                    headerBytes[count - 2] == '\r' &&
                    headerBytes[count - 1] == '\n')
                {
                    break;
                }
            }

            var headers = Encoding.ASCII.GetString([.. headerBytes]);
            var lines = headers.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            RequestLine = lines.Length > 0 ? lines[0] : null;
            var contentLength = 0;
            foreach (var line in lines)
            {
                if (line.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase))
                {
                    ContentType = line["Content-Type:".Length..].Trim();
                }
                else if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(line["Content-Length:".Length..].Trim(), out var parsed))
                {
                    contentLength = parsed;
                }
            }

            var bodyBytes = new byte[contentLength];
            if (contentLength > 0)
            {
                await stream.ReadExactlyAsync(bodyBytes, ct);
            }

            Body = Encoding.UTF8.GetString(bodyBytes);
            var response = FormattableString.Invariant(
                $"HTTP/1.1 {_statusCode} {(_statusCode == 200 ? "OK" : "Error")}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), ct);
        }
    }
}
