using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mecmon.Core;
using Mecmon.Platform;

namespace Mecmon.Cli;

internal sealed class CliException : Exception
{
    public CliException()
    {
    }

    public CliException(string message)
        : base(message)
    {
    }

    public CliException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

internal sealed record CliGlobalOptions(
    string? Url,
    string? Socket,
    string? Token,
    string? ConfigPath,
    string? Error)
{
    public static (string[] Remaining, CliGlobalOptions Options) Parse(string[] args)
    {
        var remaining = new List<string>(args.Length);
        string? url = null;
        string? socket = null;
        string? token = null;
        string? configPath = null;
        string? error = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--url":
                    if (!TryReadValue(args, ref i, arg, ref error, out url))
                    {
                        return (remaining.ToArray(), new CliGlobalOptions(url, socket, token, configPath, error));
                    }

                    break;
                case "--socket":
                    if (!TryReadValue(args, ref i, arg, ref error, out socket))
                    {
                        return (remaining.ToArray(), new CliGlobalOptions(url, socket, token, configPath, error));
                    }

                    break;
                case "--token":
                    if (!TryReadValue(args, ref i, arg, ref error, out token))
                    {
                        return (remaining.ToArray(), new CliGlobalOptions(url, socket, token, configPath, error));
                    }

                    break;
                case "--config":
                    if (!TryReadValue(args, ref i, arg, ref error, out configPath))
                    {
                        return (remaining.ToArray(), new CliGlobalOptions(url, socket, token, configPath, error));
                    }

                    break;
                default:
                    remaining.Add(arg);
                    break;
            }
        }

        return (remaining.ToArray(), new CliGlobalOptions(url, socket, token, configPath, error));
    }

    private static bool TryReadValue(
        string[] args,
        ref int index,
        string option,
        ref string? error,
        out string? value)
    {
        if (index + 1 >= args.Length)
        {
            value = null;
            error = FormattableString.Invariant($"Missing value for {option}");
            return false;
        }

        value = args[++index];
        return true;
    }
}

internal sealed record CliConnection(string? SocketPath, string? BaseUrl, string? Token);

internal static class CliConnectionResolver
{
    public static CliConnection Resolve(CliGlobalOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Error is not null)
        {
            throw new CliException(options.Error);
        }

        if (!string.IsNullOrWhiteSpace(options.Url) && !string.IsNullOrWhiteSpace(options.Socket))
        {
            throw new CliException("Use either --url or --socket, not both.");
        }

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

        if (!string.IsNullOrWhiteSpace(options.Socket))
        {
            return new CliConnection(options.Socket, null, token);
        }

        if (!string.IsNullOrWhiteSpace(options.Url))
        {
            return new CliConnection(null, NormalizeUrl(options.Url), token);
        }

        if (OperatingSystem.IsLinux())
        {
            var socketPath = FirstNonBlank(config?.Api.UnixSocket, paths.ApiSocketPath);
            if (socketPath is not null)
            {
                return new CliConnection(socketPath, null, token);
            }

            if (config?.Api.Http.Enabled == true)
            {
                return new CliConnection(null, NormalizeUrl(config.Api.Http.Listen), token);
            }
        }
        else if (config?.Api.Http.Enabled == true)
        {
            return new CliConnection(null, NormalizeUrl(config.Api.Http.Listen), token);
        }

        throw new CliException(
            "No daemon API endpoint is configured. Enable api.http or pass --url or --socket.");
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
        var candidate = trimmed.Contains("://", StringComparison.Ordinal)
            ? trimmed
            : FormattableString.Invariant($"http://{trimmed}");
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new CliException(FormattableString.Invariant($"Invalid API URL '{value}'."));
        }

        return candidate;
    }
}

internal sealed record CliHttpResult(int StatusCode, bool IsSuccess, string Body);

internal sealed class CliApiClient : IDisposable
{
    private readonly HttpClient _client;
    private bool _disposed;

    private CliApiClient(HttpClient client)
    {
        _client = client;
    }

    public static CliApiClient Create(CliConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var handler = new SocketsHttpHandler();
        string baseAddress;
        if (connection.SocketPath is not null)
        {
            var socketPath = connection.SocketPath;
            handler.ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), ct).ConfigureAwait(false);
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
        else if (connection.BaseUrl is not null)
        {
            baseAddress = connection.BaseUrl;
        }
        else
        {
            handler.Dispose();
            throw new CliException("No API URL or Unix socket configured.");
        }

        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri(baseAddress),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        if (connection.Token is not null)
        {
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", connection.Token);
        }

        return new CliApiClient(httpClient);
    }

    public async Task<CliHttpResult> SendAsync(
        HttpMethod method,
        string path,
        string? json,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await _client.SendAsync(
                request,
                HttpCompletionOption.ResponseContentRead,
                timeoutCts.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return new CliHttpResult((int)response.StatusCode, response.IsSuccessStatusCode, body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new CliException("Timed out contacting the daemon API.");
        }
        catch (HttpRequestException ex)
        {
            throw new CliException(FormattableString.Invariant($"Cannot reach the daemon API: {ex.Message}"), ex);
        }
        catch (SocketException ex)
        {
            throw new CliException(FormattableString.Invariant($"Cannot reach the daemon API: {ex.Message}"), ex);
        }
    }

    public async Task<HttpResponseMessage> OpenEventStreamAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        try
        {
            return await _client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new CliException(FormattableString.Invariant($"Cannot reach the daemon API: {ex.Message}"), ex);
        }
        catch (SocketException ex)
        {
            throw new CliException(FormattableString.Invariant($"Cannot reach the daemon API: {ex.Message}"), ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.Dispose();
    }
}

internal static class CliErrors
{
    public static string Describe(CliHttpResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        try
        {
            using var document = JsonDocument.Parse(result.Body);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error) && error.GetString() is { } message)
            {
                if (root.TryGetProperty("errors", out var errors) &&
                    errors.ValueKind == JsonValueKind.Array &&
                    errors.GetArrayLength() > 0)
                {
                    var details = new List<string>();
                    foreach (var item in errors.EnumerateArray())
                    {
                        if (item.GetString() is { } detail)
                        {
                            details.Add(detail);
                        }
                    }

                    if (details.Count > 0)
                    {
                        return FormattableString.Invariant($"{message} {string.Join("; ", details)}");
                    }
                }

                return message;
            }

            if (root.TryGetProperty("status", out var status) && status.GetString() is { } state)
            {
                var reason = root.TryGetProperty("reason", out var reasonElement)
                    ? reasonElement.GetString()
                    : null;
                return string.IsNullOrWhiteSpace(reason)
                    ? state
                    : FormattableString.Invariant($"{state}: {reason}");
            }
        }
        catch (JsonException)
        {
        }

        return FormattableString.Invariant($"HTTP {result.StatusCode}");
    }
}

internal sealed record CliCommandRequest(string? Id, int? Minutes);

internal sealed record CliTestNotificationRequest(string? Channel);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CliCommandRequest))]
[JsonSerializable(typeof(CliTestNotificationRequest))]
internal sealed partial class CliJsonContext : JsonSerializerContext
{
}
