using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sales.Api;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Orders.Outbox;

namespace Sales.Tests;

// O outbox publica depois, em outro contexto (worker). O trace não pode se partir aí:
// a publicação tem que continuar o trace de quem gravou a mensagem (ex.: o POST /orders).
public sealed class OutboxTracePropagationTests : IDisposable
{
    private readonly List<Activity> _started = [];
    private readonly ActivityListener _listener;

    public OutboxTracePropagationTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is Telemetry.Name or "test",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = activity => { lock (_started) { _started.Add(activity); } }
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose() => _listener.Dispose();

    [Fact]
    public async Task PublishingContinuesTheTraceThatCreatedTheMessage()
    {
        using var testSource = new ActivitySource("test");
        var store = new InMemoryOutboxStore();

        // "Requisição" que cria o pedido e grava a mensagem.
        ActivityTraceId requestTraceId;
        OutboxMessage message;
        using (var request = testSource.StartActivity("POST /orders"))
        {
            Assert.NotNull(request);
            requestTraceId = request.TraceId;
            message = PaymentRequested.ToOutbox(NewOrder(), DateTimeOffset.UtcNow);
            store.Add(message);
        }

        // Depois, fora da requisição, o worker publica.
        Assert.Null(Activity.Current);
        var processor = new OutboxProcessor(store, new NoOpPublisher(), TimeProvider.System,
            Options.Create(new OutboxOptions()), NullLogger<OutboxProcessor>.Instance);
        await processor.ProcessBatchAsync(CancellationToken.None);

        // O listener é global: filtra pelo id da mensagem deste teste.
        Activity[] started;
        lock (_started)
        {
            started = [.. _started];
        }

        var publish = Assert.Single(started, a => (a.GetTagItem("messaging.message.id") as string) == message.Id.ToString());
        Assert.Equal(ActivityKind.Producer, publish.Kind);
        Assert.Equal(requestTraceId, publish.TraceId);
    }

    private static Order NewOrder() => new(
        Guid.NewGuid(), Guid.NewGuid().ToString(),
        new CreateOrderRequest(Guid.NewGuid(), [new CreateOrderItem("SKU-1", 1, 10m)], 10m, "BRL"),
        DateTimeOffset.UtcNow);

    private sealed class NoOpPublisher : IMessagePublisher
    {
        public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
