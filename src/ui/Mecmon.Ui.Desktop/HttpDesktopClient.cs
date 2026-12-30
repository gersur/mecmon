using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Mecmon.Core;
using Mecmon.Platform;
using Mecmon.Ui;

namespace Mecmon.Ui.Desktop;

internal sealed record DesktopLaunchOptions(
    bool StartMinimized,
    string? Url,
    string? Socket,
    string? Token,
    string? ConfigPath)
{
    public static DesktopLaunchOptions Parse(string[] args)
    {
        var startMinimized = false;
        string? url = null;
        string? socket = null;
        string? token = null;
        string? configPath = null;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--minimized":
                    startMinimized = true;
                    break;
                case "--url" when i + 1 < args.Length:
                    url = args[++i];
                    break;
                case "--socket" when i + 1 < args.Length:
                    socket = args[++i];
                    break;
                case "--token" when i + 1 < args.Length:
                    token = args[++i];
                    break;
                case "--config" when i + 1 < args.Length:
                    configPath = args[++i];
                    break;
            }
        }

        return new DesktopLaunchOptions(startMinimized, url, socket, token, configPath);
    }
}

internal sealed class HttpDesktopClient : IDisposable
{
    private readonly HttpClient _httpClient;

    private HttpDesktopClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
        Client = new HttpUpsClient(httpClient);
    }

    public IUpsClient Client { get; }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A bad local config falls back to default desktop connection settings.")]
    public static HttpDesktopClient Create(DesktopLaunchOptions options)
    {
        var paths = PlatformPaths.ForCurrentPlatform();
        var configPath = string.IsNullOrWhiteSpace(options.ConfigPath) ? paths.ConfigFile : options.ConfigPath;
        MecmonConfig? config = null;
        if (File.Exists(configPath))
        {
            try
            {
                config = ConfigJson.LoadFile(configPath);
            }
            catch (Exception ex) when (ex is ConfigLoadException or ConfigValidationException)
            {
                config = null;
            }
        }

        var token = FirstNonBlank(
            options.Token,
            Environment.GetEnvironmentVariable("MECMON_API_TOKEN"),
            config?.Api.Token);
        var handler = new SocketsHttpHandler();
        string baseAddress;
        if (!string.IsNullOrWhiteSpace(options.Url))
        {
            baseAddress = NormalizeUrl(options.Url);
        }
        else if (!OperatingSystem.IsWindows())
        {
            var socketPath = FirstNonBlank(options.Socket, config?.Api.UnixSocket, paths.ApiSocketPath);
            if (socketPath is not null)
            {
                var path = socketPath;
                handler.ConnectCallback = async (_, ct) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                };
                baseAddress = "http://localhost";
            }
            else if (config?.Api.Http.Enabled == true)
            {
                baseAddress = NormalizeUrl(config.Api.Http.Listen);
            }
            else
            {
                baseAddress = "http://127.0.0.1:8080";
            }
        }
        else
        {
            baseAddress = "http://127.0.0.1:8080";
        }

        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(baseAddress),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return new HttpDesktopClient(client);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private static string? FirstNonBlank(params string?[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(values[i]))
            {
                return values[i];
            }
        }

        return null;
    }

    private static string NormalizeUrl(string value)
    {
        var trimmed = value.Trim().TrimEnd('/');
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = FormattableString.Invariant($"http://{trimmed}");
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new UiApiException(FormattableString.Invariant($"Invalid API URL '{value}'."));
        }

        return trimmed;
    }
}
