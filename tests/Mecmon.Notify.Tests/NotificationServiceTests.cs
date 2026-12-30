using System.Net;
using System.Net.Sockets;
using System.Text;
using Mecmon.Core;
using Mecmon.Notify;

namespace Mecmon.Notify.Tests;

public sealed class NotificationServiceTests
{
    [Fact]
    public async Task Enqueue_filters_by_event_and_dispatches_desktop_notifications()
    {
        var notifier = new FakeUserNotifier();
        var service = new NotificationService(
            new NotifyConfig { Desktop = true, Events = ["power_lost"] },
            notifier,
            hostName: "host-1");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var run = service.RunAsync(cts.Token);

        service.Enqueue(new PolicyEvent(PolicyEventKind.BatteryLow, DateTimeOffset.UtcNow));
        Assert.Empty(notifier.Notifications);

        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        service.Enqueue(new PolicyEvent(PolicyEventKind.PowerLost, timestamp, "mains"));
        await WaitUntilAsync(() => notifier.Count == 1);

        var notification = notifier.Notifications[0];
        Assert.Equal("power_lost", notification.EventKind);
        Assert.Equal("mecmon: Mains power lost", notification.Title);
        Assert.Equal(UserNotificationSeverity.Warning, notification.Severity);

        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Empty_event_list_notifies_all_and_configure_updates_filter()
    {
        var notifier = new FakeUserNotifier();
        var service = new NotificationService(new NotifyConfig(), notifier, hostName: "host-1");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var run = service.RunAsync(cts.Token);

        service.Enqueue(new PolicyEvent(PolicyEventKind.SelfTestStarted, DateTimeOffset.UtcNow));
        await WaitUntilAsync(() => notifier.Count == 1);

        service.Configure(new NotifyConfig { Desktop = true, Events = ["power_lost"] });
        service.Enqueue(new PolicyEvent(PolicyEventKind.SelfTestFinished, DateTimeOffset.UtcNow));
        await Task.Delay(100);
        Assert.Single(notifier.Notifications);

        service.Configure(new NotifyConfig { Desktop = false });
        service.Enqueue(new PolicyEvent(PolicyEventKind.PowerLost, DateTimeOffset.UtcNow));
        await Task.Delay(100);
        Assert.Single(notifier.Notifications);

        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task SendTest_reports_desktop_success_and_disabled_channels()
    {
        var notifier = new FakeUserNotifier();
        var service = new NotificationService(new NotifyConfig { Desktop = true }, notifier, hostName: "host-1");

        var desktop = await service.SendTestAsync("desktop");
        Assert.True(desktop.Success);
        Assert.Null(desktop.Error);
        Assert.Single(desktop.Results);
        Assert.True(desktop.Results[0].Success);
        Assert.Equal("desktop", desktop.Results[0].Channel);
        Assert.Single(notifier.Notifications);
        Assert.Equal("test", notifier.Notifications[0].EventKind);

        var smtp = await service.SendTestAsync("smtp");
        Assert.False(smtp.Success);
        Assert.Equal("SMTP is not configured.", smtp.Results[0].Error);

        var webhook = await service.SendTestAsync("webhook");
        Assert.False(webhook.Success);
        Assert.Equal("Webhook is not configured.", webhook.Results[0].Error);

        var all = await service.SendTestAsync(null);
        Assert.True(all.Success);
        Assert.Single(all.Results);
        Assert.Equal("desktop", all.Results[0].Channel);

        var invalid = await service.SendTestAsync("pager");
        Assert.False(invalid.Success);
        Assert.Contains("Unknown notification channel", invalid.Error, StringComparison.Ordinal);
        Assert.Empty(invalid.Results);
    }

    [Fact]
    public async Task Smtp_channel_sends_test_mail_through_mailkit()
    {
        await using var server = new FakeSmtpServer();
        var notifier = new FakeUserNotifier();
        var config = new NotifyConfig
        {
            Desktop = false,
            Smtp = new SmtpConfig
            {
                Host = "127.0.0.1",
                Port = server.Port,
                UseTls = false,
                From = "mecmon@example.com",
                To = ["ops@example.com"],
            },
        };
        var service = new NotificationService(config, notifier, hostName: "host-1");

        var result = await service.SendTestAsync("smtp");

        Assert.True(result.Success, result.Error);
        var channel = Assert.Single(result.Results);
        Assert.Equal("smtp", channel.Channel);
        Assert.True(channel.Success);
        await server.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(server.Commands, command => command.StartsWith("MAIL FROM:", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(server.Commands, command => command.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(server.MessageData);
        Assert.Contains("Subject: [mecmon] Test notification on host-1", server.MessageData, StringComparison.Ordinal);
        Assert.Contains("This is a test notification from mecmon.", server.MessageData, StringComparison.Ordinal);
        Assert.Contains("Host: host-1", server.MessageData, StringComparison.Ordinal);
        Assert.Empty(notifier.Notifications);
    }

    [Fact]
    public async Task Webhook_channel_posts_json_and_reports_failures_without_skipping_desktop()
    {
        await using var server = new FakeHttpServer(200);
        var notifier = new FakeUserNotifier();
        var config = new NotifyConfig
        {
            Desktop = true,
            Webhook = FormattableString.Invariant($"http://127.0.0.1:{server.Port}/hook"),
        };
        var service = new NotificationService(config, notifier, hostName: "host-1");

        var result = await service.SendTestAsync("all");

        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.Results.Length);
        Assert.Equal("desktop", result.Results[0].Channel);
        Assert.Equal("webhook", result.Results[1].Channel);
        Assert.Single(notifier.Notifications);
        await server.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("POST /hook HTTP/1.1", server.RequestLine);
        Assert.Contains("\"event\":\"test\"", server.Body, StringComparison.Ordinal);
        Assert.Contains("\"title\":\"mecmon: Test notification\"", server.Body, StringComparison.Ordinal);
        Assert.Contains("\"host\":\"host-1\"", server.Body, StringComparison.Ordinal);

        await using var failingServer = new FakeHttpServer(500);
        var failingConfig = new NotifyConfig
        {
            Desktop = true,
            Webhook = FormattableString.Invariant($"http://127.0.0.1:{failingServer.Port}/hook"),
        };
        service.Configure(failingConfig);
        var failed = await service.SendTestAsync("all");

        Assert.False(failed.Success);
        Assert.Equal(2, failed.Results.Length);
        Assert.True(failed.Results[0].Success);
        Assert.False(failed.Results[1].Success);
        Assert.Contains("HTTP 500", failed.Results[1].Error, StringComparison.Ordinal);
        Assert.Equal(2, notifier.Count);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Timed out waiting for a notification.");
            }

            await Task.Delay(20);
        }
    }

    private sealed class FakeUserNotifier : IUserNotifier
    {
        private readonly object _gate = new();
        private readonly List<UserNotification> _notifications = [];

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _notifications.Count;
                }
            }
        }

        public UserNotification[] Notifications
        {
            get
            {
                lock (_gate)
                {
                    return [.. _notifications];
                }
            }
        }

        public ValueTask NotifyAsync(UserNotification notification, CancellationToken ct = default)
        {
            lock (_gate)
            {
                _notifications.Add(notification);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeSmtpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(15));

        public FakeSmtpServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Completion = Task.Run(() => RunAsync(_cts.Token));
        }

        public int Port { get; }

        public List<string> Commands { get; } = [];

        public string? MessageData { get; private set; }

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
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true)
            {
                NewLine = "\r\n",
                AutoFlush = true,
            };

            writer.WriteLine("220 localhost ESMTP");
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null)
                {
                    break;
                }

                Commands.Add(line);
                if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
                {
                    writer.WriteLine("250-localhost");
                    writer.WriteLine("250 OK");
                }
                else if (line.StartsWith("MAIL FROM:", StringComparison.OrdinalIgnoreCase))
                {
                    writer.WriteLine("250 OK");
                }
                else if (line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                {
                    writer.WriteLine("250 OK");
                }
                else if (line.Equals("DATA", StringComparison.OrdinalIgnoreCase))
                {
                    writer.WriteLine("354 End data with <CR><LF>.<CR><LF>");
                    var data = new StringBuilder();
                    while (true)
                    {
                        var dataLine = await reader.ReadLineAsync(ct);
                        if (dataLine is null || dataLine == ".")
                        {
                            break;
                        }

                        if (data.Length > 0)
                        {
                            data.Append("\r\n");
                        }

                        data.Append(dataLine);
                    }

                    MessageData = data.ToString();
                    writer.WriteLine("250 OK");
                }
                else if (line.Equals("QUIT", StringComparison.OrdinalIgnoreCase))
                {
                    writer.WriteLine("221 Bye");
                    break;
                }
                else
                {
                    writer.WriteLine("250 OK");
                }
            }
        }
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
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(line["Content-Length:".Length..].Trim(), out var parsed))
                {
                    contentLength = parsed;
                    break;
                }
            }

            if (contentLength > 0)
            {
                var bodyBytes = new byte[contentLength];
                await stream.ReadExactlyAsync(bodyBytes, ct);
                Body = Encoding.UTF8.GetString(bodyBytes);
            }
            else
            {
                Body = string.Empty;
            }

            var response = FormattableString.Invariant(
                $"HTTP/1.1 {_statusCode} {(_statusCode == 200 ? "OK" : "Error")}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), ct);
        }
    }
}
