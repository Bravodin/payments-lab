using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Payments.Api.Features.Payments;

namespace Payments.Tests.Sql;

// Ponta a ponta: duas instâncias da API (dois "pods") usando o mesmo SQL Server.
[Collection(SqlServerTests.Name)]
public sealed class CreatePaymentSqlEndpointTests(SqlServerFixture sql)
{
    [Fact]
    public async Task TwoInstancesWithSameKeyChargeOnce()
    {
        var provider = new CountingProvider();
        await using var podA = CreateApi(provider);
        await using var podB = CreateApi(provider);
        using var clientA = podA.CreateClient();
        using var clientB = podB.CreateClient();

        var key = $"test-{Guid.NewGuid():N}";
        var body = new CreatePaymentRequest(Guid.NewGuid(), 50m, "BRL");

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            PostAsync(i % 2 == 0 ? clientA : clientB, key, body)));

        var ids = new HashSet<string?>();
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.True(response.IsSuccessStatusCode, $"Status: {response.StatusCode}");
                var json = await response.Content.ReadFromJsonAsync<JsonElement>();
                ids.Add(json.GetProperty("id").GetString());
            }
        }

        Assert.Single(ids);
        Assert.Equal(1, provider.Calls);
    }

    private WebApplicationFactory<Program> CreateApi(IPaymentProvider provider) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Testing")
            .UseSetting("ConnectionStrings:Payments", sql.ConnectionString)
            .ConfigureTestServices(services => services.AddSingleton(provider)));

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string key, CreatePaymentRequest body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/payments", UriKind.Relative))
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private sealed class CountingProvider : IPaymentProvider
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public async Task<bool> ChargeAsync(Payment payment, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            await Task.Delay(100, cancellationToken);
            return true;
        }

        public Task<ProviderChargeStatus> GetStatusAsync(Guid paymentId, CancellationToken cancellationToken) =>
            Task.FromResult(ProviderChargeStatus.Pending);
    }
}
