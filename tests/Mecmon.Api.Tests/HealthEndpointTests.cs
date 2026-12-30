using System.Net;
using System.Net.Http;
using Mecmon.Api;

namespace Mecmon.Api.Tests;

public sealed class HealthEndpointTests
{
    [Fact]
    public async Task Health_returns_ok_json()
    {
        var backend = new FakeApiBackend();
        await using var server = await TestApiServer.StartAsync(backend);
        using var client = server.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), CancellationToken.None);
        var body = await response.Content.ReadAsStringAsync(CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("{\"status\":\"ok\"}", body);
    }
}
