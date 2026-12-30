using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mecmon.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace Mecmon.Api;

public static class ApiServer
{
    public static WebApplication Build(ApiServerOptions options, IApiBackend backend)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(backend);

        if (options.HttpEndpoint is null && string.IsNullOrWhiteSpace(options.UnixSocketPath))
        {
            throw new ArgumentException("At least one API listener must be configured.", nameof(options));
        }

        var token = string.IsNullOrWhiteSpace(options.Token) ? null : options.Token;
        var builder = WebApplication.CreateSlimBuilder([]);
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            if (!string.IsNullOrWhiteSpace(options.UnixSocketPath))
            {
                kestrel.ListenUnixSocket(options.UnixSocketPath);
            }

            if (options.HttpEndpoint is { } endpoint)
            {
                kestrel.Listen(endpoint.Address, endpoint.Port);
            }
        });
        builder.Services.ConfigureHttpJsonOptions(static jsonOptions =>
            jsonOptions.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonContext.Default));
        builder.Services.AddSingleton(backend);

        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            if (token is not null && context.Request.Path.StartsWithSegments("/api"))
            {
                var authorization = context.Request.Headers.Authorization.ToString();
                if (!IsAuthorized(authorization, token))
                {
                    await backend.RecordApiAuditAsync(
                        "api_auth_failed",
                        FormattableString.Invariant($"{context.Request.Method} {context.Request.Path}"),
                        context.RequestAborted).ConfigureAwait(false);
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.ContentType = "application/json";
                    context.Response.Headers["WWW-Authenticate"] = "Bearer";
                    await JsonSerializer.SerializeAsync(
                        context.Response.Body,
                        new ApiErrorResponse("Unauthorized."),
                        ApiJsonContext.Default.ApiErrorResponse,
                        context.RequestAborted).ConfigureAwait(false);
                    return;
                }

                if (!HttpMethods.IsGet(context.Request.Method))
                {
                    await backend.RecordApiAuditAsync(
                        context.Request.Path.StartsWithSegments("/api/v1/agents") ? "agent_pairing" : "api_token_used",
                        FormattableString.Invariant($"{context.Request.Method} {context.Request.Path}"),
                        context.RequestAborted).ConfigureAwait(false);
                }
            }
            else if (token is null &&
                     context.Request.Path.StartsWithSegments("/api/v1/agents") &&
                     !HttpMethods.IsGet(context.Request.Method))
            {
                await backend.RecordApiAuditAsync(
                    "agent_pairing",
                    FormattableString.Invariant($"{context.Request.Method} {context.Request.Path}"),
                    context.RequestAborted).ConfigureAwait(false);
            }

            await next(context).ConfigureAwait(false);
        });

        PhysicalFileProvider? staticProvider = null;
        if (!string.IsNullOrWhiteSpace(options.StaticWebRoot))
        {
            var staticRoot = Path.GetFullPath(options.StaticWebRoot);
            if (Directory.Exists(staticRoot) && File.Exists(Path.Combine(staticRoot, "index.html")))
            {
                staticProvider = new PhysicalFileProvider(staticRoot);
                var contentTypeProvider = new FileExtensionContentTypeProvider();
                contentTypeProvider.Mappings[".dat"] = "application/octet-stream";
                app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = staticProvider });
                app.UseStaticFiles(new StaticFileOptions
                {
                    FileProvider = staticProvider,
                    ContentTypeProvider = contentTypeProvider,
                });
            }
        }

        app.MapGet("/health", static () =>
            Results.Json(new HealthResponse("ok"), ApiJsonContext.Default.HealthResponse));

        app.MapGet("/api/v1/status", static (IApiBackend api) =>
            Results.Json(api.GetStatus(), ApiJsonContext.Default.ApiStatusResponse));

        app.MapGet("/api/v1/device", static (IApiBackend api) =>
        {
            var status = api.GetStatus();
            return status.Device is { } device
                ? Results.Json(device, ApiJsonContext.Default.ApiDeviceInfo)
                : Results.Json(
                    new ApiErrorResponse("No UPS device is connected."),
                    ApiJsonContext.Default.ApiErrorResponse,
                    statusCode: StatusCodes.Status404NotFound);
        });

        app.MapGet("/api/v1/events", static (HttpContext context, IApiBackend api, CancellationToken ct) =>
            StreamEventsAsync(context, api, ct));

        app.MapGet("/api/v1/history", static (
            HttpContext context,
            IApiBackend api,
            CancellationToken ct) => GetHistoryAsync(context, api, ct));

        app.MapGet("/api/v1/history/events", static (
            HttpContext context,
            IApiBackend api,
            CancellationToken ct) => GetHistoryEventsAsync(context, api, ct));

        app.MapGet("/api/v1/history/stats", static async (IApiBackend api, CancellationToken ct) =>
            Results.Json(
                await api.GetHistoryStatsAsync(ct).ConfigureAwait(false),
                ApiJsonContext.Default.ApiHistoryStatsResponse));

        app.MapGet("/api/v1/config", static (IApiBackend api) =>
            Results.Json(api.GetConfig(), ApiJsonContext.Default.MecmonConfig));

        app.MapPut("/api/v1/config", static (
            HttpContext context,
            IApiBackend api,
            CancellationToken ct) => PutConfigAsync(context, api, ct));

        app.MapPost("/api/v1/commands", static (
            HttpContext context,
            IApiBackend api,
            CancellationToken ct) => PostCommandAsync(context, api, ct));

        app.MapPost("/api/v1/notify/test", static (
            HttpContext context,
            IApiBackend api,
            CancellationToken ct) => PostTestNotificationAsync(context, api, ct));

        app.MapGet("/api/v1/agents", static () =>
            Results.Json(
                new ApiAgentsResponse([]),
                ApiJsonContext.Default.ApiAgentsResponse));

        app.MapPost("/api/v1/agents", static () =>
            Results.Json(
                new ApiErrorResponse("Agent pairing is not available in this version."),
                ApiJsonContext.Default.ApiErrorResponse,
                statusCode: StatusCodes.Status501NotImplemented));

        app.MapDelete("/api/v1/agents/{id}", static (string id) =>
            Results.Json(
                new ApiErrorResponse(FormattableString.Invariant(
                    $"Agent '{id}' cannot be removed: pairing is not available in this version.")),
                ApiJsonContext.Default.ApiErrorResponse,
                statusCode: StatusCodes.Status501NotImplemented));

        if (staticProvider is not null)
        {
            var provider = staticProvider;
            app.MapFallback(async context =>
            {
                if (context.Request.Path.StartsWithSegments("/api") ||
                    context.Request.Path.StartsWithSegments("/health"))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                var index = provider.GetFileInfo("index.html");
                if (!index.Exists)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.SendFileAsync(index, context.RequestAborted).ConfigureAwait(false);
            });
        }

        return app;
    }

    private static bool IsAuthorized(string header, string token)
    {
        if (!AuthenticationHeaderValue.TryParse(header, out var parsed) ||
            !string.Equals(parsed.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(parsed.Parameter))
        {
            return false;
        }

        var expected = Encoding.UTF8.GetBytes(token);
        var actual = Encoding.UTF8.GetBytes(parsed.Parameter);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static async Task StreamEventsAsync(
        HttpContext context,
        IApiBackend api,
        CancellationToken ct)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers["Cache-Control"] = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        using var subscription = api.SubscribeEvents();
        try
        {
            await context.Response.WriteAsync(": connected\n\n", ct).ConfigureAwait(false);
            await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);

            while (!ct.IsCancellationRequested)
            {
                bool hasData;
                try
                {
                    hasData = await subscription.Reader
                        .WaitToReadAsync(ct)
                        .AsTask()
                        .WaitAsync(TimeSpan.FromSeconds(15), ct)
                        .ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    await context.Response.WriteAsync(": ping\n\n", ct).ConfigureAwait(false);
                    await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);
                    continue;
                }

                if (!hasData)
                {
                    break;
                }

                while (subscription.Reader.TryRead(out var apiEvent))
                {
                    var data = JsonSerializer.Serialize(apiEvent, ApiJsonContext.Default.ApiEvent);
                    var frame = FormattableString.Invariant($"event: {apiEvent.Kind}\ndata: {data}\n\n");
                    await context.Response.WriteAsync(frame, ct).ConfigureAwait(false);
                }

                await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private static async Task<IResult> GetHistoryAsync(
        HttpContext context,
        IApiBackend api,
        CancellationToken ct)
    {
        var query = context.Request.Query;
        var now = DateTimeOffset.UtcNow;

        var to = now;
        if (query.TryGetValue("to", out var toValue) && !string.IsNullOrWhiteSpace(toValue))
        {
            if (!TryParseTime(toValue.ToString(), out to))
            {
                return Error(StatusCodes.Status400BadRequest, "Invalid 'to' timestamp.");
            }
        }

        var from = to - TimeSpan.FromHours(24);
        if (query.TryGetValue("from", out var fromValue) && !string.IsNullOrWhiteSpace(fromValue))
        {
            if (!TryParseTime(fromValue.ToString(), out from))
            {
                return Error(StatusCodes.Status400BadRequest, "Invalid 'from' timestamp.");
            }
        }

        if (from > to)
        {
            return Error(StatusCodes.Status400BadRequest, "'from' must not be after 'to'.");
        }

        TimeSpan? step = null;
        if (query.TryGetValue("step", out var stepValue) && !string.IsNullOrWhiteSpace(stepValue))
        {
            if (!TryParseStep(stepValue.ToString(), out step, out var error))
            {
                return Error(StatusCodes.Status400BadRequest, error!);
            }
        }

        var response = await api.QueryHistoryAsync(from, to, step, ct).ConfigureAwait(false);
        return Results.Json(response, ApiJsonContext.Default.ApiHistoryResponse);
    }

    private static async Task<IResult> GetHistoryEventsAsync(
        HttpContext context,
        IApiBackend api,
        CancellationToken ct)
    {
        var query = context.Request.Query;
        var now = DateTimeOffset.UtcNow;

        var to = now;
        if (query.TryGetValue("to", out var toValue) && !string.IsNullOrWhiteSpace(toValue))
        {
            if (!TryParseTime(toValue.ToString(), out to))
            {
                return Error(StatusCodes.Status400BadRequest, "Invalid 'to' timestamp.");
            }
        }

        var from = to - TimeSpan.FromHours(24);
        if (query.TryGetValue("from", out var fromValue) && !string.IsNullOrWhiteSpace(fromValue))
        {
            if (!TryParseTime(fromValue.ToString(), out from))
            {
                return Error(StatusCodes.Status400BadRequest, "Invalid 'from' timestamp.");
            }
        }

        if (from > to)
        {
            return Error(StatusCodes.Status400BadRequest, "'from' must not be after 'to'.");
        }

        var limit = 100;
        if (query.TryGetValue("limit", out var limitValue) && !string.IsNullOrWhiteSpace(limitValue))
        {
            if (!int.TryParse(limitValue.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) ||
                limit is < 1 or > 1000)
            {
                return Error(StatusCodes.Status400BadRequest, "Invalid 'limit': use 1-1000.");
            }
        }

        var offset = 0;
        if (query.TryGetValue("offset", out var offsetValue) && !string.IsNullOrWhiteSpace(offsetValue))
        {
            if (!int.TryParse(offsetValue.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out offset) ||
                offset < 0)
            {
                return Error(StatusCodes.Status400BadRequest, "Invalid 'offset': use a non-negative integer.");
            }
        }

        string? severity = null;
        if (query.TryGetValue("severity", out var severityValue) && !string.IsNullOrWhiteSpace(severityValue))
        {
            var candidate = severityValue.ToString();
            if (!string.Equals(candidate, "All severities", StringComparison.Ordinal))
            {
                if (!LogEventCatalog.Severities.Contains(candidate))
                {
                    return Error(StatusCodes.Status400BadRequest, "Invalid 'severity' filter.");
                }

                severity = candidate;
            }
        }

        string? module = null;
        if (query.TryGetValue("module", out var moduleValue) && !string.IsNullOrWhiteSpace(moduleValue))
        {
            var candidate = moduleValue.ToString();
            if (!string.Equals(candidate, "All modules", StringComparison.Ordinal))
            {
                if (!LogEventCatalog.Modules.Contains(candidate))
                {
                    return Error(StatusCodes.Status400BadRequest, "Invalid 'module' filter.");
                }

                module = candidate;
            }
        }

        var sortBy = "Time";
        if (query.TryGetValue("sort", out var sortValue) && !string.IsNullOrWhiteSpace(sortValue))
        {
            sortBy = sortValue.ToString()
                .Replace("time", "Time", StringComparison.OrdinalIgnoreCase)
                .Replace("severity", "Severity", StringComparison.OrdinalIgnoreCase)
                .Replace("module", "Module", StringComparison.OrdinalIgnoreCase)
                .Replace("description", "Description", StringComparison.OrdinalIgnoreCase);
            if (sortBy is not ("Time" or "Severity" or "Module" or "Description"))
            {
                return Error(StatusCodes.Status400BadRequest, "Invalid 'sort' column.");
            }
        }

        var descending = true;
        if (query.TryGetValue("order", out var orderValue) && !string.IsNullOrWhiteSpace(orderValue))
        {
            if (string.Equals(orderValue.ToString(), "asc", StringComparison.OrdinalIgnoreCase))
            {
                descending = false;
            }
            else if (!string.Equals(orderValue.ToString(), "desc", StringComparison.OrdinalIgnoreCase))
            {
                return Error(StatusCodes.Status400BadRequest, "Invalid 'order': use asc or desc.");
            }
        }

        string? search = null;
        if (query.TryGetValue("search", out var searchValue) && !string.IsNullOrWhiteSpace(searchValue))
        {
            search = searchValue.ToString();
        }

        var response = await api.QueryEventsAsync(
            from,
            to,
            search,
            severity,
            module,
            sortBy,
            descending,
            offset,
            limit,
            ct).ConfigureAwait(false);
        return Results.Json(response, ApiJsonContext.Default.ApiHistoryEventsResponse);
    }

    private static async Task<IResult> PutConfigAsync(
        HttpContext context,
        IApiBackend api,
        CancellationToken ct)
    {
        string body;
        using (var reader = new StreamReader(context.Request.Body, Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        MecmonConfig config;
        try
        {
            config = ConfigJson.Deserialize(body);
        }
        catch (ConfigValidationException ex)
        {
            return Results.Json(
                new ApiErrorResponse("Invalid configuration.", [.. ex.Errors]),
                ApiJsonContext.Default.ApiErrorResponse,
                statusCode: StatusCodes.Status400BadRequest);
        }
        catch (ConfigLoadException ex)
        {
            return Error(StatusCodes.Status400BadRequest, ex.Message);
        }

        try
        {
            var saved = await api.UpdateConfigAsync(config, ct).ConfigureAwait(false);
            return Results.Json(saved, ApiJsonContext.Default.MecmonConfig);
        }
        catch (ConfigValidationException ex)
        {
            return Results.Json(
                new ApiErrorResponse("Invalid configuration.", [.. ex.Errors]),
                ApiJsonContext.Default.ApiErrorResponse,
                statusCode: StatusCodes.Status400BadRequest);
        }
        catch (ConfigLoadException ex)
        {
            return Error(StatusCodes.Status400BadRequest, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error(StatusCodes.Status500InternalServerError, FormattableString.Invariant(
                $"Cannot save configuration: {ex.Message}"));
        }
    }

    private static async Task<IResult> PostCommandAsync(
        HttpContext context,
        IApiBackend api,
        CancellationToken ct)
    {
        ApiCommandRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync(
                context.Request.Body,
                ApiJsonContext.Default.ApiCommandRequest,
                ct).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return Error(StatusCodes.Status400BadRequest, FormattableString.Invariant(
                $"Invalid command JSON: {ex.Message}"));
        }

        if (request is null)
        {
            return Error(StatusCodes.Status400BadRequest, "Command JSON is empty.");
        }

        if (!ApiCommandCatalog.TryResolve(request.Id, request.Minutes, out var resolved, out var error))
        {
            return Error(StatusCodes.Status400BadRequest, error!);
        }

        var response = await api.ExecuteCommandAsync(resolved!, ct).ConfigureAwait(false);
        var statusCode = response.Status switch
        {
            "ok" => StatusCodes.Status200OK,
            "notSupported" => StatusCodes.Status409Conflict,
            "unavailable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status422UnprocessableEntity,
        };

        return Results.Json(
            response,
            ApiJsonContext.Default.ApiCommandResponse,
            statusCode: statusCode);
    }

    private static async Task<IResult> PostTestNotificationAsync(
        HttpContext context,
        IApiBackend api,
        CancellationToken ct)
    {
        string body;
        using (var reader = new StreamReader(context.Request.Body, Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        ApiTestNotificationRequest? request = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                request = JsonSerializer.Deserialize(
                    body,
                    ApiJsonContext.Default.ApiTestNotificationRequest);
            }
            catch (JsonException ex)
            {
                return Error(StatusCodes.Status400BadRequest, FormattableString.Invariant(
                    $"Invalid notification request JSON: {ex.Message}"));
            }
        }

        var channel = request?.Channel;
        if (!string.IsNullOrWhiteSpace(channel))
        {
            channel = channel.Trim().ToLowerInvariant();
            if (channel is not ("all" or "desktop" or "smtp" or "webhook"))
            {
                return Error(
                    StatusCodes.Status400BadRequest,
                    FormattableString.Invariant($"Unknown notification channel '{request?.Channel}'."));
            }
        }
        else
        {
            channel = null;
        }

        var response = await api.SendTestNotificationAsync(channel, ct).ConfigureAwait(false);
        return Results.Json(response, ApiJsonContext.Default.ApiTestNotificationResponse);
    }

    private static IResult Error(int statusCode, string message)
    {
        return Results.Json(
            new ApiErrorResponse(message),
            ApiJsonContext.Default.ApiErrorResponse,
            statusCode: statusCode);
    }

    private static bool TryParseTime(string value, out DateTimeOffset timestamp)
    {
        var trimmed = value.Trim();
        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSeconds))
        {
            try
            {
                timestamp = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                timestamp = default;
                return false;
            }
        }

        return DateTimeOffset.TryParse(
            trimmed,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out timestamp);
    }

    private static bool TryParseStep(string value, out TimeSpan? step, out string? error)
    {
        step = null;
        error = null;
        var trimmed = value.Trim().ToLowerInvariant();
        if (trimmed.Length == 0)
        {
            return true;
        }

        long multiplier = 1;
        var suffix = trimmed[^1];
        if (suffix is 's' or 'm' or 'h' or 'd')
        {
            trimmed = trimmed[..^1];
            multiplier = suffix switch
            {
                's' => 1,
                'm' => 60,
                'h' => 3600,
                'd' => 86400,
                _ => 1,
            };
        }

        if (!long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) ||
            amount <= 0)
        {
            error = "Invalid 'step': use positive seconds or a duration such as 30s, 5m, 1h.";
            return false;
        }

        try
        {
            var seconds = checked(amount * multiplier);
            step = TimeSpan.FromSeconds(seconds);
            return true;
        }
        catch (OverflowException)
        {
            error = "Invalid 'step': duration is too large.";
            return false;
        }
    }
}

public sealed class ApiHost : IAsyncDisposable
{
    private readonly ApiServerOptions _options;
    private readonly IApiBackend _backend;
    private WebApplication? _app;
    private string? _boundSocketPath;

    public ApiHost(ApiServerOptions options, IApiBackend backend)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(backend);
        _options = options;
        _backend = backend;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_app is not null)
        {
            throw new InvalidOperationException("The API host is already running.");
        }

        if (!string.IsNullOrWhiteSpace(_options.UnixSocketPath))
        {
            await PrepareUnixSocketAsync(_options.UnixSocketPath, ct).ConfigureAwait(false);
        }

        var app = ApiServer.Build(_options, _backend);
        try
        {
            await app.StartAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _app = app;
        _boundSocketPath = string.IsNullOrWhiteSpace(_options.UnixSocketPath)
            ? null
            : _options.UnixSocketPath;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        var app = _app;
        _app = null;
        if (app is not null)
        {
            try
            {
                await app.StopAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                await app.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (_boundSocketPath is { } socketPath)
        {
            _boundSocketPath = null;
            try
            {
                if (File.Exists(socketPath))
                {
                    File.Delete(socketPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task PrepareUnixSocketAsync(string socketPath, CancellationToken ct)
    {
        if (!File.Exists(socketPath))
        {
            return;
        }

        var inUse = false;
        try
        {
            using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await probe.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), ct).ConfigureAwait(false);
            inUse = true;
        }
        catch (Exception ex) when (ex is SocketException or IOException or ArgumentException)
        {
        }

        if (inUse)
        {
            throw new IOException(FormattableString.Invariant(
                $"Unix socket '{socketPath}' is already in use."));
        }

        File.Delete(socketPath);
    }
}
