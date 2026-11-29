using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Payments.Api.Features.Payments;

namespace Payments.Tests;

// Contrato esperado do POST /payments:
// - cabeçalho Idempotency-Key obrigatório;
// - corpo { "orderId": "<guid>", "amount": 100, "currency": "BRL" };
// - resposta com "id" e "status" (status como texto, ex.: "Paid").
public sealed class CreatePaymentEndpointTests : IDisposable
{
    private static readonly Guid OrderId = Guid.NewGuid();

    private readonly StubPaymentProvider _provider = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public CreatePaymentEndpointTests()
    {
        // Ambiente "Testing": sem connection string, a API usa o armazenamento em memória.
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Testing")
            .ConfigureTestServices(services =>
                services.AddSingleton<IPaymentProvider>(_provider)));
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task MissingIdempotencyKeyReturns400()
    {
        using var response = await PostAsync(idempotencyKey: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _provider.Calls);
    }

    [Fact]
    public async Task SameKeyAndSameBodyReturnsSamePaymentWithoutChargingAgain()
    {
        using var first = await PostAsync("key-1");
        using var retry = await PostAsync("key-1");

        Assert.True(first.IsSuccessStatusCode, $"Primeira chamada: {first.StatusCode}");
        Assert.True(retry.IsSuccessStatusCode, $"Repetição: {retry.StatusCode}");
        Assert.Equal(await ReadAsync(first, "id"), await ReadAsync(retry, "id"));
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task SameKeyWithDifferentBodyReturns422()
    {
        using var first = await PostAsync("key-1", amount: 100m);
        using var retry = await PostAsync("key-1", amount: 500m);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, retry.StatusCode);
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task DifferentKeysCreateDifferentPayments()
    {
        using var first = await PostAsync("key-1");
        using var second = await PostAsync("key-2");

        Assert.NotEqual(await ReadAsync(first, "id"), await ReadAsync(second, "id"));
        Assert.Equal(2, _provider.Calls);
    }

    [Fact]
    public async Task ConcurrentRequestsWithSameKeyChargeOnce()
    {
        _provider.Delay = TimeSpan.FromMilliseconds(200);

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => PostAsync("key-1")));

        var ids = new HashSet<string?>();
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.True(response.IsSuccessStatusCode, $"Status: {response.StatusCode}");
                ids.Add(await ReadAsync(response, "id"));
            }
        }

        Assert.Single(ids);
        Assert.Equal(1, _provider.Calls);
    }

    [Theory]
    [InlineData(true, "Paid")]
    [InlineData(false, "Failed")]
    public async Task ProviderAnswerDefinesFinalStatus(bool approved, string expectedStatus)
    {
        _provider.Approved = approved;

        using var response = await PostAsync("key-1");

        Assert.True(response.IsSuccessStatusCode, $"Status: {response.StatusCode}");
        Assert.Equal(expectedStatus, await ReadAsync(response, "status"));
    }

    [Theory]
    [InlineData(typeof(TimeoutException))]
    [InlineData(typeof(TaskCanceledException))] // é o que o HttpClient lança no timeout
    public async Task ProviderTimeoutLeavesPaymentUnknown(Type exceptionType)
    {
        _provider.Failure = (Exception)Activator.CreateInstance(exceptionType)!;

        using var response = await PostAsync("key-1");

        Assert.True(response.IsSuccessStatusCode, $"Status: {response.StatusCode}");
        Assert.Equal("Unknown", await ReadAsync(response, "status"));
    }

    [Fact]
    public async Task RetryAfterTimeoutDoesNotChargeAgain()
    {
        _provider.Failure = new TimeoutException();
        using var first = await PostAsync("key-1");

        _provider.Failure = null;
        using var retry = await PostAsync("key-1");

        Assert.Equal("Unknown", await ReadAsync(retry, "status"));
        Assert.Equal(1, _provider.Calls);
    }

    private async Task<HttpResponseMessage> PostAsync(string? idempotencyKey, decimal amount = 100m)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/payments", UriKind.Relative))
        {
            Content = JsonContent.Create(new CreatePaymentRequest(OrderId, amount, "BRL"))
        };

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await _client.SendAsync(request);
    }

    private static async Task<string?> ReadAsync(HttpResponseMessage response, string property)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty(property).GetString();
    }

    private sealed class StubPaymentProvider : IPaymentProvider
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);
        public bool Approved { get; set; } = true;
        public Exception? Failure { get; set; }
        public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(20);

        public async Task<bool> ChargeAsync(Payment payment, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            await Task.Delay(Delay, cancellationToken);

            if (Failure is not null)
            {
                throw Failure;
            }

            return Approved;
        }

        // Não usado nestes testes: a reconciliação não roda durante eles.
        public Task<ProviderChargeStatus> GetStatusAsync(Guid paymentId, CancellationToken cancellationToken) =>
            Task.FromResult(ProviderChargeStatus.NotFound);
    }
}
