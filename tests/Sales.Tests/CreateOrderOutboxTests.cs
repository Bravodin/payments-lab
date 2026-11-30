using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Orders.Outbox;

namespace Sales.Tests;

public sealed class CreateOrderOutboxTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory =
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseEnvironment("Testing"));
    private readonly HttpClient _client;

    public CreateOrderOutboxTests() => _client = _factory.CreateClient();

    private InMemoryOutboxStore Outbox => _factory.Services.GetRequiredService<InMemoryOutboxStore>();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task CreatingOrderWritesPaymentRequestedToOutbox()
    {
        using var response = await PostAsync("key-1", ValidRequest());
        var order = await response.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = order.GetProperty("id").GetGuid();

        var message = Assert.Single(Outbox.Messages);
        var payload = PaymentRequested.FromJson(message.Payload);

        Assert.Equal(PaymentRequested.MessageType, message.Type);
        Assert.Equal("payment-requests", message.Destination);
        Assert.Equal(orderId, payload.OrderId);
        Assert.Equal(26m, payload.Amount);
        Assert.Equal("BRL", payload.Currency);
        Assert.Equal($"order-{orderId}", payload.IdempotencyKey);
        Assert.Null(message.ProcessedAt);
    }

    [Fact]
    public async Task ReplayDoesNotWriteAnotherMessage()
    {
        using var first = await PostAsync("key-1", ValidRequest());
        using var retry = await PostAsync("key-1", ValidRequest());

        Assert.Single(Outbox.Messages);
    }

    [Fact]
    public async Task RejectedRequestDoesNotWriteMessage()
    {
        using var response = await PostAsync("key-1", ValidRequest() with { Total = 1m });

        Assert.Empty(Outbox.Messages);
    }

    private static CreateOrderRequest ValidRequest() => new(
        Guid.NewGuid(),
        [new CreateOrderItem("SKU-1", 2, 10.50m), new CreateOrderItem("SKU-2", 1, 5m)],
        26m,
        "BRL");

    private async Task<HttpResponseMessage> PostAsync(string key, CreateOrderRequest body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/orders", UriKind.Relative))
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("Idempotency-Key", key);
        return await _client.SendAsync(request);
    }
}
