using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Orders.Outbox;
using Sales.Tests.Sql;

namespace Sales.Tests.ServiceBus;

// Ponta a ponta com SQL Server e emulador do Service Bus reais.
[Collection(SqlServerTests.Name)]
public sealed class OrderToServiceBusTests(SqlServerFixture sql, ServiceBusFixture serviceBus)
{
    [Fact]
    public async Task CreatedOrderReachesThePaymentRequestsQueue()
    {
        await using var api = CreateApi();
        using var client = api.CreateClient();

        var orderId = await CreateOrderAsync(client, new CreateOrderRequest(
            Guid.NewGuid(), [new CreateOrderItem("SKU-1", 3, 12.30m)], 36.90m, "BRL"));

        await using var bus = new ServiceBusClient(serviceBus.ConnectionString);
        await using var receiver = bus.CreateReceiver(PaymentRequested.Destination);

        PaymentRequested? received = null;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (received is null && DateTime.UtcNow < deadline)
        {
            var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(5));
            if (message is null)
            {
                continue;
            }

            await receiver.CompleteMessageAsync(message);
            var payload = PaymentRequested.FromJson(message.Body.ToString());
            if (payload.OrderId == orderId)
            {
                Assert.Equal(PaymentRequested.MessageType, message.Subject);
                received = payload;
            }
        }

        Assert.NotNull(received);
        Assert.Equal(36.90m, received.Amount);
        Assert.Equal($"order-{orderId}", received.IdempotencyKey);
    }

    [Fact]
    public async Task PaymentResultFromQueueMarksOrderPaid()
    {
        await using var api = CreateApi();
        using var client = api.CreateClient();
        var orderId = await CreateOrderAsync(client, new CreateOrderRequest(
            Guid.NewGuid(), [new CreateOrderItem("SKU-1", 1, 50m)], 50m, "BRL"));

        // Simula a Payments respondendo (duas vezes: a repetição tem que ser ignorada).
        await using var bus = new ServiceBusClient(serviceBus.ConnectionString);
        await using var sender = bus.CreateSender(PaymentResult.Queue);
        var result = new PaymentResult(Guid.NewGuid(), orderId, PaymentResult.Paid, 50m, "BRL", DateTimeOffset.UtcNow).ToJson();
        await sender.SendMessageAsync(new ServiceBusMessage(result) { MessageId = "result-1" });
        await sender.SendMessageAsync(new ServiceBusMessage(result) { MessageId = "result-1" });

        string? status = null;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (status != "Paid" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(500);
            var order = await client.GetFromJsonAsync<JsonElement>(new Uri($"/orders/{orderId}", UriKind.Relative));
            status = order.GetProperty("status").GetString();
        }

        Assert.Equal("Paid", status);
    }

    private WebApplicationFactory<Program> CreateApi() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Testing")
            .UseSetting("ConnectionStrings:Sales", sql.ConnectionString)
            .UseSetting("ConnectionStrings:ServiceBus", serviceBus.ConnectionString)
            .UseSetting("Outbox:PollInterval", "00:00:00.200"));

    private static async Task<Guid> CreateOrderAsync(HttpClient client, CreateOrderRequest body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/orders", UriKind.Relative))
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("Idempotency-Key", $"test-{Guid.NewGuid():N}");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
