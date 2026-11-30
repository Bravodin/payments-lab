using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Sales.Api.Features.Orders;

namespace Sales.Tests;

public sealed class CreateOrderEndpointTests : IDisposable
{
    private static readonly Guid CustomerId = Guid.NewGuid();

    private readonly WebApplicationFactory<Program> _factory =
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseEnvironment("Testing"));
    private readonly HttpClient _client;

    public CreateOrderEndpointTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task CreatesOrderAsPendingPayment()
    {
        using var response = await PostAsync("key-1", ValidRequest());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("PendingPayment", body.GetProperty("status").GetString());
        Assert.Equal(26m, body.GetProperty("total").GetDecimal());
        Assert.NotNull(response.Headers.Location);
    }

    [Fact]
    public async Task CreatedOrderCanBeRead()
    {
        using var created = await PostAsync("key-1", ValidRequest());

        using var read = await _client.GetAsync(created.Headers.Location);
        var body = await read.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(2, body.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task UnknownOrderReturns404()
    {
        using var response = await _client.GetAsync(new Uri($"/orders/{Guid.NewGuid()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MissingIdempotencyKeyReturns400()
    {
        using var response = await PostAsync(null, ValidRequest());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SameKeyAndBodyReturnsSameOrder()
    {
        using var first = await PostAsync("key-1", ValidRequest());
        using var retry = await PostAsync("key-1", ValidRequest());

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(await IdAsync(first), await IdAsync(retry));
    }

    [Fact]
    public async Task SameKeyWithOtherBodyReturns422()
    {
        using var first = await PostAsync("key-1", ValidRequest());
        using var retry = await PostAsync("key-1", ValidRequest() with { Items = [new CreateOrderItem("SKU-9", 1, 26m)] });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, retry.StatusCode);
    }

    [Fact]
    public async Task TotalThatDoesNotMatchItemsReturns422()
    {
        using var response = await PostAsync("key-1", ValidRequest() with { Total = 25m });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task ConcurrentRequestsWithSameKeyCreateOneOrder()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => PostAsync("key-1", ValidRequest())));

        var ids = new HashSet<string?>();
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.True(response.IsSuccessStatusCode, $"Status: {response.StatusCode}");
                ids.Add(await IdAsync(response));
            }
        }

        Assert.Single(ids);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
    }

    public static TheoryData<string, CreateOrderRequest> InvalidRequests() => new()
    {
        { "sem itens", ValidRequest() with { Items = [], Total = 0m } },
        { "quantidade zero", ValidRequest() with { Items = [new CreateOrderItem("SKU-1", 0, 10m)], Total = 0m } },
        { "preço negativo", ValidRequest() with { Items = [new CreateOrderItem("SKU-1", 1, -10m)], Total = -10m } },
        { "preço com 3 casas", ValidRequest() with { Items = [new CreateOrderItem("SKU-1", 1, 10.001m)], Total = 10.001m } },
        { "sku repetido", ValidRequest() with { Items = [new CreateOrderItem("SKU-1", 1, 10m), new CreateOrderItem("SKU-1", 1, 10m)], Total = 20m } },
        { "moeda inválida", ValidRequest() with { Currency = "real" } },
        { "sem cliente", ValidRequest() with { CustomerId = Guid.Empty } },
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task InvalidRequestReturns400(string scenario, CreateOrderRequest request)
    {
        using var response = await PostAsync("key-1", request);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{scenario}: {response.StatusCode}");
    }

    private static CreateOrderRequest ValidRequest() => new(
        CustomerId,
        [new CreateOrderItem("SKU-1", 2, 10.50m), new CreateOrderItem("SKU-2", 1, 5m)],
        26m,
        "BRL");

    private async Task<HttpResponseMessage> PostAsync(string? key, CreateOrderRequest body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/orders", UriKind.Relative))
        {
            Content = JsonContent.Create(body)
        };
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await _client.SendAsync(request);
    }

    private static async Task<string?> IdAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
}
