using Microsoft.Extensions.Logging.Abstractions;
using Payments.Api.Features.Payments;
using Payments.Api.Messaging;

namespace Payments.Tests;

public class PaymentRequestedHandlerTests
{
    private readonly InMemoryOutboxStore _outbox = new();
    private readonly StubProvider _provider = new();
    private readonly PaymentRequestedHandler _handler;

    public PaymentRequestedHandlerTests()
    {
        var payments = new CreatePaymentHandler(new InMemoryPaymentStore(_outbox), _provider, TimeProvider.System);
        _handler = new PaymentRequestedHandler(payments, NullLogger<PaymentRequestedHandler>.Instance);
    }

    [Fact]
    public async Task ValidRequestChargesAndWritesPaymentCompleted()
    {
        var request = NewRequest();

        var outcome = await _handler.HandleAsync("msg-1", request.ToJson(), CancellationToken.None);

        Assert.Equal(MessageAction.Complete, outcome.Action);
        var message = Assert.Single(_outbox.Messages);
        Assert.Equal(PaymentResult.Completed, message.Type);
        Assert.Equal(PaymentResult.Queue, message.Destination);
        var result = PaymentResult.FromJson(message.Payload);
        Assert.Equal(request.OrderId, result.OrderId);
        Assert.Equal("Paid", result.Status);
        Assert.Equal(request.Amount, result.Amount);
    }

    [Fact]
    public async Task DuplicateMessageChargesOnce()
    {
        var body = NewRequest().ToJson();

        var first = await _handler.HandleAsync("msg-1", body, CancellationToken.None);
        var duplicate = await _handler.HandleAsync("msg-1", body, CancellationToken.None);

        Assert.Equal(MessageAction.Complete, first.Action);
        Assert.Equal(MessageAction.Complete, duplicate.Action);
        Assert.Equal(1, _provider.Calls);
        Assert.Single(_outbox.Messages);
    }

    [Fact]
    public async Task DeclinedChargeWritesPaymentFailed()
    {
        _provider.Approved = false;

        await _handler.HandleAsync("msg-1", NewRequest().ToJson(), CancellationToken.None);

        var message = Assert.Single(_outbox.Messages);
        Assert.Equal(PaymentResult.Failed, message.Type);
        Assert.Equal("Failed", PaymentResult.FromJson(message.Payload).Status);
    }

    [Fact]
    public async Task ProviderTimeoutWritesNoResultYet()
    {
        _provider.Failure = new TimeoutException();

        var outcome = await _handler.HandleAsync("msg-1", NewRequest().ToJson(), CancellationToken.None);

        // Unknown não é resultado: a reconciliação decide depois (e aí grava a mensagem).
        Assert.Equal(MessageAction.Complete, outcome.Action);
        Assert.Empty(_outbox.Messages);
    }

    [Theory]
    [InlineData("isto não é json")]
    [InlineData("{}")]
    [InlineData("{\"orderId\":\"00000000-0000-0000-0000-000000000000\",\"amount\":10,\"currency\":\"BRL\",\"idempotencyKey\":\"k\"}")]
    [InlineData("{\"orderId\":\"7b1e2c3d-4f5a-4b6c-8d9e-0f1a2b3c4d5e\",\"amount\":10,\"currency\":\"BRL\"}")]
    public async Task MalformedMessageGoesToDeadLetter(string body)
    {
        var outcome = await _handler.HandleAsync("msg-1", body, CancellationToken.None);

        Assert.Equal(MessageAction.DeadLetter, outcome.Action);
        Assert.Equal(0, _provider.Calls);
    }

    [Fact]
    public async Task InvalidBusinessDataGoesToDeadLetter()
    {
        var outcome = await _handler.HandleAsync("msg-1", (NewRequest() with { Currency = "real" }).ToJson(), CancellationToken.None);

        Assert.Equal(MessageAction.DeadLetter, outcome.Action);
        Assert.Equal(0, _provider.Calls);
    }

    [Fact]
    public async Task SameKeyWithOtherAmountGoesToDeadLetter()
    {
        var request = NewRequest();
        await _handler.HandleAsync("msg-1", request.ToJson(), CancellationToken.None);

        var outcome = await _handler.HandleAsync("msg-2", (request with { Amount = 999m }).ToJson(), CancellationToken.None);

        Assert.Equal(MessageAction.DeadLetter, outcome.Action);
        Assert.Equal(1, _provider.Calls);
    }

    private static PaymentRequested NewRequest()
    {
        var orderId = Guid.NewGuid();
        return new PaymentRequested(orderId, Guid.NewGuid(), 159.70m, "BRL", $"order-{orderId}", DateTimeOffset.UtcNow);
    }

    private sealed class StubProvider : IPaymentProvider
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);
        public bool Approved { get; set; } = true;
        public Exception? Failure { get; set; }

        public Task<bool> ChargeAsync(Payment payment, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Failure is null ? Task.FromResult(Approved) : Task.FromException<bool>(Failure);
        }

        public Task<ProviderChargeStatus> GetStatusAsync(Guid paymentId, CancellationToken cancellationToken) =>
            Task.FromResult(ProviderChargeStatus.Pending);
    }
}
