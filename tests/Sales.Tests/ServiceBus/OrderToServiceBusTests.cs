using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using DotNet.Testcontainers.Builders;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Orders.Outbox;
using Sales.Tests.Sql;
using Testcontainers.ServiceBus;

namespace Sales.Tests.ServiceBus;

// Ponta a ponta: POST /orders -> outbox no SQL Server -> publicador -> fila no emulador do Service Bus.
[Collection(SqlServerTests.Name)]
public sealed class OrderToServiceBusTests(SqlServerFixture sql) : IAsyncLifetime
{
    // Mesmo Config.json do docker compose (fila payment-requests).
    private static readonly string EmulatorConfig =
        Path.Combine(AppContext.BaseDirectory, "servicebus-emulator", "Config.json");

    private readonly ServiceBusContainer _serviceBus =
        new ServiceBusBuilder("mcr.microsoft.com/azure-messaging/servicebus-emulator:latest")
            .WithAcceptLicenseAgreement(true)
            .WithResourceMapping(FilePath.Of(EmulatorConfig), DirectoryPath.Of("/ServiceBus_Emulator/ConfigFiles/"))
            .Build();

    public Task InitializeAsync() => _serviceBus.StartAsync();

    public async Task DisposeAsync() => await _serviceBus.DisposeAsync();

    [Fact]
    public async Task CreatedOrderReachesThePaymentRequestsQueue()
    {
        await using var api = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Testing")
            .UseSetting("ConnectionStrings:Sales", sql.ConnectionString)
            .UseSetting("ConnectionStrings:ServiceBus", _serviceBus.GetConnectionString())
            .UseSetting("Outbox:PollInterval", "00:00:00.200"));
        using var client = api.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/orders", UriKind.Relative))
        {
            Content = JsonContent.Create(new CreateOrderRequest(
                Guid.NewGuid(), [new CreateOrderItem("SKU-1", 3, 12.30m)], 36.90m, "BRL"))
        };
        request.Headers.Add("Idempotency-Key", $"test-{Guid.NewGuid():N}");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var orderId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using var serviceBus = new ServiceBusClient(_serviceBus.GetConnectionString());
        await using var receiver = serviceBus.CreateReceiver(PaymentRequested.Destination);

        // Pode haver mensagens de outros testes da coleção (mesmo banco): procura a deste pedido.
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
                Assert.Equal("application/json", message.ContentType);
                received = payload;
            }
        }

        Assert.NotNull(received);
        Assert.Equal(36.90m, received.Amount);
        Assert.Equal("BRL", received.Currency);
        Assert.Equal($"order-{orderId}", received.IdempotencyKey);
    }
}
