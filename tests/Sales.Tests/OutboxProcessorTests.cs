using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Orders.Outbox;

namespace Sales.Tests;

public class OutboxProcessorTests
{
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly InMemoryOutboxStore _store = new();
    private readonly FakePublisher _publisher = new();
    private readonly OutboxProcessor _processor;

    public OutboxProcessorTests()
    {
        var options = Options.Create(new OutboxOptions
        {
            BatchSize = 10,
            LockDuration = TimeSpan.FromSeconds(30),
            MaxRetryDelay = TimeSpan.FromMinutes(5)
        });
        _processor = new OutboxProcessor(_store, _publisher, _clock, options, NullLogger<OutboxProcessor>.Instance);
    }

    [Fact]
    public async Task PublishesPendingMessageAndMarksItProcessed()
    {
        var message = AddMessage();

        var published = await _processor.ProcessBatchAsync(CancellationToken.None);

        Assert.Equal(1, published);
        Assert.Equal([message.Id], _publisher.PublishedIds);
        Assert.NotNull(message.ProcessedAt);
    }

    [Fact]
    public async Task ProcessedMessageIsNeverPublishedAgain()
    {
        AddMessage();
        await _processor.ProcessBatchAsync(CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(1));

        await _processor.ProcessBatchAsync(CancellationToken.None);

        Assert.Single(_publisher.PublishedIds);
    }

    [Fact]
    public async Task BrokerDownKeepsMessagePendingAndRetriesLater()
    {
        var message = AddMessage();
        _publisher.Fail = true;

        await _processor.ProcessBatchAsync(CancellationToken.None);

        Assert.Null(message.ProcessedAt);
        Assert.Equal(1, message.Attempts);
        Assert.NotNull(message.LastError);

        // Antes da espera da nova tentativa (2 s), não tenta de novo.
        _clock.Advance(TimeSpan.FromSeconds(1));
        _publisher.Fail = false;
        await _processor.ProcessBatchAsync(CancellationToken.None);
        Assert.Null(message.ProcessedAt);

        // Depois da espera, o broker voltou: publica.
        _clock.Advance(TimeSpan.FromSeconds(2));
        await _processor.ProcessBatchAsync(CancellationToken.None);
        Assert.NotNull(message.ProcessedAt);
        Assert.Equal([message.Id], _publisher.PublishedIds);
    }

    [Fact]
    public async Task RetryDelayGrowsAndIsCapped()
    {
        var message = AddMessage();
        _publisher.Fail = true;

        for (var attempt = 1; attempt <= 12; attempt++)
        {
            await _processor.ProcessBatchAsync(CancellationToken.None);
            _clock.Advance(TimeSpan.FromMinutes(10));
        }

        Assert.Equal(12, message.Attempts);
        // 2^12 s passaria de uma hora; o limite é 5 minutos.
        Assert.True(message.LockedUntil - _clock.GetUtcNow() <= TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task CrashAfterPublishingRepublishesWithSameMessageId()
    {
        var message = AddMessage();

        // Publicador "cai" depois de enviar e antes de marcar como enviada.
        var claimed = await _store.ClaimBatchAsync(10, TimeSpan.FromSeconds(30), _clock.GetUtcNow());
        await _publisher.PublishAsync(claimed[0], CancellationToken.None);

        // Passada a reserva, outro publicador pega a mesma mensagem.
        _clock.Advance(TimeSpan.FromSeconds(31));
        await _processor.ProcessBatchAsync(CancellationToken.None);

        // Saiu duas vezes, com o MESMO id: o consumidor reconhece a repetição.
        Assert.Equal([message.Id, message.Id], _publisher.PublishedIds);
        Assert.NotNull(message.ProcessedAt);
    }

    [Fact]
    public async Task ReservedMessageIsNotTakenByAnotherPublisher()
    {
        AddMessage();
        await _store.ClaimBatchAsync(10, TimeSpan.FromSeconds(30), _clock.GetUtcNow());

        var published = await _processor.ProcessBatchAsync(CancellationToken.None);

        Assert.Equal(0, published);
    }

    private OutboxMessage AddMessage()
    {
        var order = new Order(
            Guid.NewGuid(),
            Guid.NewGuid().ToString(),
            new CreateOrderRequest(Guid.NewGuid(), [new CreateOrderItem("SKU-1", 1, 10m)], 10m, "BRL"),
            _clock.GetUtcNow());
        var message = PaymentRequested.ToOutbox(order, _clock.GetUtcNow());
        _store.Add(message);
        return message;
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class FakePublisher : IMessagePublisher
    {
        public bool Fail { get; set; }

        public List<Guid> PublishedIds { get; } = [];

        public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new InvalidOperationException("Service Bus fora do ar.");
            }

            PublishedIds.Add(message.Id);
            return Task.CompletedTask;
        }
    }
}
