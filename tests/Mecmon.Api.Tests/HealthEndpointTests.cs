using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Mecmon.Api;

namespace Mecmon.Api.Tests;

public sealed class HealthEndpointTests
{
    [Fact]
    public async Task Health_returns_ok_json()
    {
        var port = GetFreePort();
        await using var app = SpikeApi.Build([], port);
        await app.StartAsync(CancellationToken.None);
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", port).Uri,
            };

            using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), CancellationToken.None);
            var body = await response.Content.ReadAsStringAsync(CancellationToken.None);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("{\"status\":\"ok\"}", body);
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
        }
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
