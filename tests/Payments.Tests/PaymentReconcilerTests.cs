using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Payments.Api.Features.Payments;
using Payments.Api.Features.Payments.Reconciliation;

namespace Payments.Tests;

public class PaymentReconcilerTests
{
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan NotFoundFailAfter = TimeSpan.FromHours(24);

    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly InMemoryPaymentStore _store = new();
    private readonly StubProvider _provider = new();
    private readonly PaymentReconciler _reconciler;

    public PaymentReconcilerTests()
    {
        var options = Options.Create(new ReconciliationOptions
        {
            StaleAfter = StaleAfter,
            NotFoundFailAfter = NotFoundFailAfter,
            ProviderTimeout = TimeSpan.FromMilliseconds(200)
        });

        _reconciler = new PaymentReconciler(_store, _provider, _clock, options, NullLogger<PaymentReconciler>.Instance);
    }

    [Fact]
    public async Task StaleProcessingBecomesUnknownWhenProviderHasNoAnswer()
    {
        var payment = await AddAsync(PaymentStatus.Processing);
        _provider.Statuses[payment.Id] = ProviderChargeStatus.Pending;
        _clock.Advance(StaleAfter + TimeSpan.FromMinutes(1));

        await _reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Equal(PaymentStatus.Unknown, payment.Status);
    }

    [Theory]
    [InlineData(PaymentStatus.Processing, ProviderChargeStatus.Paid, PaymentStatus.Paid)]
    [InlineData(PaymentStatus.Processing, ProviderChargeStatus.Failed, PaymentStatus.Failed)]
    [InlineData(PaymentStatus.Unknown, ProviderChargeStatus.Paid, PaymentStatus.Paid)]
    [InlineData(PaymentStatus.Unknown, ProviderChargeStatus.Failed, PaymentStatus.Failed)]
    public async Task ProviderAnswerResolvesPayment(PaymentStatus initial, ProviderChargeStatus answer, PaymentStatus expected)
    {
        var payment = await AddAsync(initial);
        _provider.Statuses[payment.Id] = answer;
        _clock.Advance(StaleAfter + TimeSpan.FromMinutes(1));

        var resolved = await _reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Equal(expected, payment.Status);
        Assert.Equal(1, resolved);
    }

    [Fact]
    public async Task ProviderPendingKeepsUnknown()
    {
        var payment = await AddAsync(PaymentStatus.Unknown);
        _provider.Statuses[payment.Id] = ProviderChargeStatus.Pending;
        _clock.Advance(StaleAfter + TimeSpan.FromMinutes(1));

        var resolved = await _reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Equal(PaymentStatus.Unknown, payment.Status);
        Assert.Equal(0, resolved);
    }

    [Fact]
    public async Task ProviderErrorKeepsUnknownAndRetriesNextRound()
    {
        var payment = await AddAsync(PaymentStatus.Unknown);
        _provider.Failing.Add(payment.Id);
        _clock.Advance(StaleAfter + TimeSpan.FromMinutes(1));

        await _reconciler.ReconcileAsync(CancellationToken.None);
        Assert.Equal(PaymentStatus.Unknown, payment.Status);

        // Provedor volta na rodada seguinte.
        _provider.Failing.Clear();
        _provider.Statuses[payment.Id] = ProviderChargeStatus.Paid;
        _clock.Advance(TimeSpan.FromMinutes(1));

        await _reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Equal(PaymentStatus.Paid, payment.Status);
        Assert.Equal(2, _provider.QueryCount(payment.Id));
    }

    [Fact]
    public async Task ProviderTimeoutKeepsUnknown()
    {
        var payment = await AddAsync(PaymentStatus.Unknown);
        _provider.Hang = true;
        _clock.Advance(StaleAfter + TimeSpan.FromMinutes(1));

        await _reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Equal(PaymentStatus.Unknown, payment.Status);
    }

    [Fact]
    public async Task NotFoundBeforeDeadlineKeepsUnknown()
    {
        var payment = await AddAsync(PaymentStatus.Unknown);
        _provider.Statuses[payment.Id] = ProviderChargeStatus.NotFound;
        _clock.Advance(NotFoundFailAfter - TimeSpan.FromMinutes(1));

        await _reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Equal(PaymentStatus.Unknown, payment.Status);
    }

    [Fact]
    public async Task NotFoundAfterDeadlineBecomesFailed()
    {
        var payment = await AddAsync(PaymentStatus.Unknown);
        _provider.Statuses[payment.Id] = ProviderChargeStatus.NotFound;
        _clock.Advance(NotFoundFailAfter);

        await _reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Equal(PaymentStatus.Failed, payment.Status);
    }

    [Theory]
    [InlineData(PaymentStatus.Processing)]
    [InlineData(PaymentStatus.Unknown)]
    public async Task PaymentWithinStaleWindowIsNotQueried(PaymentStatus initial)
    {
        var payment = await AddAsync(initial);
        _provider.Statuses[payment.Id] = ProviderChargeStatus.Paid;
        _clock.Advance(StaleAfter - TimeSpan.FromSeconds(1));

        await _reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Equal(initial, payment.Status);
        Assert.Equal(0, _provider.QueryCount(payment.Id));
    }

    [Theory]
    [InlineData(PaymentStatus.Paid)]
    [InlineData(PaymentStatus.Failed)]
    [InlineData(PaymentStatus.Pending)]
    public async Task PaymentsOutsideProcessingOrUnknownAreNeverQueried(PaymentStatus initial)
    {
        var payment = await AddAsync(initial);
        _clock.Advance(NotFoundFailAfter * 2);

        await _reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Equal(initial, payment.Status);
        Assert.Equal(0, _provider.QueryCount(payment.Id));
    }

    [Fact]
    public async Task OneProviderErrorDoesNotBlockOtherPayments()
    {
        var broken = await AddAsync(PaymentStatus.Unknown);
        var healthy = await AddAsync(PaymentStatus.Unknown);
        _provider.Failing.Add(broken.Id);
        _provider.Statuses[healthy.Id] = ProviderChargeStatus.Paid;
        _clock.Advance(StaleAfter + TimeSpan.FromMinutes(1));

        var resolved = await _reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Equal(PaymentStatus.Unknown, broken.Status);
        Assert.Equal(PaymentStatus.Paid, healthy.Status);
        Assert.Equal(1, resolved);
    }

    // Cria o pagamento na hora atual do relógio e leva até o estado pedido.
    private async Task<Payment> AddAsync(PaymentStatus status)
    {
        var payment = new Payment(
            Guid.NewGuid(),
            Guid.NewGuid().ToString(),
            new CreatePaymentRequest(Guid.NewGuid(), 100m, "BRL"),
            _clock.GetUtcNow());

        await _store.GetOrAddAsync(payment);

        var now = _clock.GetUtcNow();
        if (status != PaymentStatus.Pending)
        {
            payment.MarkProcessing(now);
        }

        switch (status)
        {
            case PaymentStatus.Unknown:
                payment.MarkUnknown(now);
                break;
            case PaymentStatus.Paid:
                payment.MarkPaid(now);
                break;
            case PaymentStatus.Failed:
                payment.MarkFailed(now);
                break;
        }

        return payment;
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class StubProvider : IPaymentProvider
    {
        private readonly List<Guid> _queries = [];

        public Dictionary<Guid, ProviderChargeStatus> Statuses { get; } = [];
        public HashSet<Guid> Failing { get; } = [];
        public bool Hang { get; set; }

        public int QueryCount(Guid paymentId) => _queries.Count(id => id == paymentId);

        public Task<bool> ChargeAsync(Payment payment, CancellationToken cancellationToken) =>
            throw new NotSupportedException("A reconciliação não cobra, só consulta.");

        public async Task<ProviderChargeStatus> GetStatusAsync(Guid paymentId, CancellationToken cancellationToken)
        {
            _queries.Add(paymentId);

            if (Hang)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (Failing.Contains(paymentId))
            {
                throw new HttpRequestException("Provedor fora do ar.");
            }

            return Statuses.GetValueOrDefault(paymentId, ProviderChargeStatus.Pending);
        }
    }
}
