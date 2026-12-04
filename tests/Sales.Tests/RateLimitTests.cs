using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Sales.Api;

namespace Sales.Tests;

public sealed class RateLimitTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory =
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Testing")
            .UseSetting("RateLimit:PerClientPerMinute", "2"));
    private readonly HttpClient _client;

    public RateLimitTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task ClientOverTheLimitGets429WithRetryAfter()
    {
        await GetOrderAsync("203.0.113.1");
        await GetOrderAsync("203.0.113.1");

        using var limited = await GetOrderAsync("203.0.113.1");

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
    }

    [Fact]
    public async Task EachClientIpHasItsOwnLimit()
    {
        await GetOrderAsync("203.0.113.1");
        await GetOrderAsync("203.0.113.1");

        using var other = await GetOrderAsync("203.0.113.2");

        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task HealthIsNotLimited()
    {
        for (var i = 0; i < 5; i++)
        {
            using var response = await _client.GetAsync(new Uri("/health/live", UriKind.Relative));
            Assert.NotEqual(HttpStatusCode.TooManyRequests, response.StatusCode);
        }
    }

    private async Task<HttpResponseMessage> GetOrderAsync(string clientIp)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/orders/{Guid.NewGuid()}");
        request.Headers.Add(ClientRateLimit.ClientIpHeader, clientIp);
        return await _client.SendAsync(request);
    }
}
