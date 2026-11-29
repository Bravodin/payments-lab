using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Sales.Tests;

public class HealthEndpointTests
{
    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task ProbesAreHealthy(string path)
    {
        await using var api = new WebApplicationFactory<Program>();
        using var client = api.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
