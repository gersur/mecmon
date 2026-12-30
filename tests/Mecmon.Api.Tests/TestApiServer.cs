using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;

namespace Mecmon.Api.Tests;

internal sealed class TestApiServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private TestApiServer(WebApplication app, int port, string? token)
    {
        _app = app;
        Port = port;
        Token = token;
    }

    public int Port { get; }

    public string Url => FormattableString.Invariant($"http://127.0.0.1:{Port}");

    public string? Token { get; }

    public static async Task<TestApiServer> StartAsync(
        FakeApiBackend backend,
        string? token = null,
        string? staticWebRoot = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        var port = GetFreePort();
        var options = new ApiServerOptions(
            new IPEndPoint(IPAddress.Loopback, port),
            null,
            token,
            staticWebRoot);
        var app = ApiServer.Build(options, backend);
        await app.StartAsync(CancellationToken.None);
        return new TestApiServer(app, port, token);
    }

    public HttpClient CreateClient(string? token = null)
    {
        var client = new HttpClient
        {
            BaseAddress = new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", Port).Uri,
        };
        if (!string.IsNullOrWhiteSpace(token))
        {
            client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    public async ValueTask DisposeAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _app.StopAsync(cts.Token);
        await _app.DisposeAsync();
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
