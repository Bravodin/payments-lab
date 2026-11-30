using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Payments.Tests;

public class PaymentProviderConfigTests
{
    [Fact]
    public async Task ReadyIsDegradedWithoutProviderKey()
    {
        await using var api = CreateApi(apiKey: null);
        using var client = api.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));

        // Degraded não tira o pod do balanceamento (200), mas deixa o problema visível.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Degraded", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ReadyIsHealthyWithProviderKeyAndNeverExposesIt()
    {
        const string secret = "chave-super-secreta-de-teste";
        await using var api = CreateApi(apiKey: secret);
        using var client = api.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", body);
        Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
    }

    private static WebApplicationFactory<Program> CreateApi(string? apiKey) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            if (apiKey is not null)
            {
                builder.UseSetting("PaymentProvider:ApiKey", apiKey);
            }
        });
}
