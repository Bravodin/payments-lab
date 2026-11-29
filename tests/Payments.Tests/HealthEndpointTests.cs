using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Payments.Tests;

public class HealthEndpointTests
{
    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task WithoutDatabaseConfiguredBothProbesAreHealthy(string path)
    {
        // Sem connection string: armazenamento em memória, nada para checar.
        await using var api = CreateApi(connectionString: null);
        using var client = api.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task UnreachableDatabaseMakesReadyFailButNotLive()
    {
        // Porta sem SQL Server: o banco está "fora do ar".
        await using var api = CreateApi("Server=127.0.0.1,1;Database=Payments;Connect Timeout=2;TrustServerCertificate=True");
        using var client = api.CreateClient();

        using var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative));
        using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));

        // Live não olha dependências: o pod não deve ser reiniciado por causa do banco.
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        // Ready falha: o pod sai do balanceamento até o banco voltar.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateApi(string? connectionString) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            if (connectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:Payments", connectionString);
            }
        });
}
