using Azure.Messaging.ServiceBus;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Payments.Api.Features.Payments;
using Payments.Api.Messaging;
using Payments.Tests.Sql;

namespace Payments.Tests.ServiceBus;

// Ponta a ponta: fila payment-requests -> Payments (SQL real) -> fila payment-results.
[Collection(SqlServerTests.Name)]
public sealed class PaymentRequestsConsumerTests(SqlServerFixture sql, ServiceBusFixture serviceBus)
{
    [Fact]
    public async Task RequestIsChargedOnceAndResultIsPublished()
    {
        var provider = new CountingProvider();
        await using var api = CreateApi(provider);
        _ = api.Services; // sobe a API (consumidor e publicador em background)

        await using var bus = new ServiceBusClient(serviceBus.ConnectionString);
        await using var sender = bus.CreateSender(PaymentRequested.Queue);
        var orderId = Guid.NewGuid();
        var body = new PaymentRequested(orderId, Guid.NewGuid(), 75.50m, "BRL", $"order-{orderId}", DateTimeOffset.UtcNow).ToJson();

        // A mesma mensagem entregue duas vezes (ex.: a Sales caiu entre publicar e marcar).
        await sender.SendMessageAsync(new ServiceBusMessage(body) { MessageId = "req-1" });
        await sender.SendMessageAsync(new ServiceBusMessage(body) { MessageId = "req-1" });

        var result = await ReceiveResultAsync(bus, orderId);

        Assert.NotNull(result);
        Assert.Equal("Paid", result.Status);
        Assert.Equal(75.50m, result.Amount);

        // Dá tempo de a segunda entrega ser processada, e confere que não cobrou de novo.
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Equal(1, provider.CallsFor(orderId));
    }

    [Fact]
    public async Task MalformedRequestGoesToDeadLetterWithoutBlockingTheQueue()
    {
        var provider = new CountingProvider();
        await using var api = CreateApi(provider);
        _ = api.Services;

        await using var bus = new ServiceBusClient(serviceBus.ConnectionString);
        await using var sender = bus.CreateSender(PaymentRequested.Queue);
        var malformedId = $"bad-{Guid.NewGuid():N}";
        await sender.SendMessageAsync(new ServiceBusMessage("isto não é json") { MessageId = malformedId });

        // Uma mensagem boa logo atrás continua sendo processada.
        var orderId = Guid.NewGuid();
        await sender.SendMessageAsync(new ServiceBusMessage(
            new PaymentRequested(orderId, Guid.NewGuid(), 10m, "BRL", $"order-{orderId}", DateTimeOffset.UtcNow).ToJson()));

        Assert.NotNull(await ReceiveResultAsync(bus, orderId));

        await using var deadLetters = bus.CreateReceiver(PaymentRequested.Queue,
            new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        ServiceBusReceivedMessage? dead = null;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (dead is null && DateTime.UtcNow < deadline)
        {
            var message = await deadLetters.ReceiveMessageAsync(TimeSpan.FromSeconds(5));
            if (message is not null)
            {
                await deadLetters.CompleteMessageAsync(message);
                if (message.MessageId == malformedId)
                {
                    dead = message;
                }
            }
        }

        Assert.NotNull(dead);
        Assert.Equal("Rejected", dead.DeadLetterReason);
    }

    private WebApplicationFactory<Program> CreateApi(IPaymentProvider provider) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Testing")
            .UseSetting("ConnectionStrings:Payments", sql.ConnectionString)
            .UseSetting("ConnectionStrings:ServiceBus", serviceBus.ConnectionString)
            .UseSetting("Outbox:PollInterval", "00:00:00.200")
            .ConfigureTestServices(services => services.AddSingleton(provider)));

    private static async Task<PaymentResult?> ReceiveResultAsync(ServiceBusClient bus, Guid orderId)
    {
        await using var receiver = bus.CreateReceiver(PaymentResult.Queue);
        // 120 s: o emulador do Service Bus no agente do pipeline às vezes demora mais de 60 s.
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline)
        {
            var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(5));
            if (message is null)
            {
                continue;
            }

            await receiver.CompleteMessageAsync(message);
            var result = PaymentResult.FromJson(message.Body.ToString());
            if (result.OrderId == orderId)
            {
                return result;
            }
        }

        return null;
    }

    private sealed class CountingProvider : IPaymentProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _calls = new();

        public int CallsFor(Guid orderId) => _calls.GetValueOrDefault(orderId);

        public Task<bool> ChargeAsync(Payment payment, CancellationToken cancellationToken)
        {
            _calls.AddOrUpdate(payment.OrderId, 1, (_, n) => n + 1);
            return Task.FromResult(true);
        }

        public Task<ProviderChargeStatus> GetStatusAsync(Guid paymentId, CancellationToken cancellationToken) =>
            Task.FromResult(ProviderChargeStatus.Pending);
    }
}
