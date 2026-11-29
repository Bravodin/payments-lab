using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Payments.Tests.Sql;

[Collection(SqlServerTests.Name)]
public sealed class HealthSqlTests(SqlServerFixture sql)
{
    [Fact]
    public async Task ReadyIsHealthyWhenDatabaseIsReachable()
    {
        await using var api = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Testing")
            .UseSetting("ConnectionStrings:Payments", sql.ConnectionString));
        using var client = api.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
