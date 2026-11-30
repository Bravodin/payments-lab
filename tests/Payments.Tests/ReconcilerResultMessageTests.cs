using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Payments.Api.Features.Payments;
using Payments.Api.Features.Payments.Reconciliation;
using Payments.Api.Messaging;

namespace Payments.Tests;

// Pagamento que ficou Unknown e só se resolveu na reconciliação: a Sales também precisa saber.
public class ReconcilerResultMessageTests
{
    [Theory]
    [InlineData(ProviderChargeStatus.Paid, PaymentResult.Completed)]
    [InlineData(ProviderChargeStatus.Failed, PaymentResult.Failed)]
    public async Task ResolvedPaymentWritesResultMessage(ProviderChargeStatus providerAnswer, string expectedType)
    {
        var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock(start);
        var outbox = new InMemoryOutboxStore();
        var store = new InMemoryPaymentStore(outbox);
        var provider = new AnswerProvider(providerAnswer);

        var payment = new Payment(Guid.NewGuid(), "key-1", new CreatePaymentRequest(Guid.NewGuid(), 10m, "BRL"), start);
        await store.GetOrAddAsync(payment);
        payment.MarkProcessing(start);
        payment.MarkUnknown(start);
        clock.Advance(TimeSpan.FromMinutes(10));

        var reconciler = new PaymentReconciler(store, provider, clock,
            Options.Create(new ReconciliationOptions()), NullLogger<PaymentReconciler>.Instance);
        await reconciler.ReconcileAsync(CancellationToken.None);

        var message = Assert.Single(outbox.Messages);
        Assert.Equal(expectedType, message.Type);
        Assert.Equal(payment.OrderId, PaymentResult.FromJson(message.Payload).OrderId);
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class AnswerProvider(ProviderChargeStatus answer) : IPaymentProvider
    {
        public Task<bool> ChargeAsync(Payment payment, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ProviderChargeStatus> GetStatusAsync(Guid paymentId, CancellationToken cancellationToken) =>
            Task.FromResult(answer);
    }
}
