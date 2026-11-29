using Payments.Api.Features.Payments;

namespace Payments.Tests;

public class PaymentTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static Payment NewPayment() =>
        new(Guid.NewGuid(), "key-1", new CreatePaymentRequest(Guid.NewGuid(), 100m, "BRL"), Now);

    [Fact]
    public void NewPaymentStartsPending()
    {
        Assert.Equal(PaymentStatus.Pending, NewPayment().Status);
    }

    [Fact]
    public void CopiesRequestData()
    {
        var request = new CreatePaymentRequest(Guid.NewGuid(), 99.90m, "BRL");

        var payment = new Payment(Guid.NewGuid(), "key-1", request, Now);

        Assert.Equal(request.OrderId, payment.OrderId);
        Assert.Equal(request.Amount, payment.Amount);
        Assert.Equal(request.Currency, payment.Currency);
        Assert.Equal("key-1", payment.IdempotencyKey);
    }

    [Fact]
    public void ProcessingThenPaid()
    {
        var payment = NewPayment();

        payment.MarkProcessing(Now);
        payment.MarkPaid(Now);

        Assert.Equal(PaymentStatus.Paid, payment.Status);
    }

    [Fact]
    public void ProcessingThenFailed()
    {
        var payment = NewPayment();

        payment.MarkProcessing(Now);
        payment.MarkFailed(Now);

        Assert.Equal(PaymentStatus.Failed, payment.Status);
    }

    [Fact]
    public void UnknownCanBeResolvedAsPaid()
    {
        var payment = NewPayment();
        payment.MarkProcessing(Now);
        payment.MarkUnknown(Now);

        payment.MarkPaid(Now);

        Assert.Equal(PaymentStatus.Paid, payment.Status);
    }

    [Fact]
    public void UnknownCanBeResolvedAsFailed()
    {
        var payment = NewPayment();
        payment.MarkProcessing(Now);
        payment.MarkUnknown(Now);

        payment.MarkFailed(Now);

        Assert.Equal(PaymentStatus.Failed, payment.Status);
    }

    [Fact]
    public void CannotSkipProcessing()
    {
        var payment = NewPayment();

        Assert.Throws<InvalidOperationException>(() => payment.MarkPaid(Now));
        Assert.Throws<InvalidOperationException>(() => payment.MarkFailed(Now));
        Assert.Throws<InvalidOperationException>(() => payment.MarkUnknown(Now));
    }

    [Fact]
    public void PaidIsFinal()
    {
        var payment = NewPayment();
        payment.MarkProcessing(Now);
        payment.MarkPaid(Now);

        Assert.Throws<InvalidOperationException>(() => payment.MarkFailed(Now));
        Assert.Throws<InvalidOperationException>(() => payment.MarkUnknown(Now));
        Assert.Throws<InvalidOperationException>(() => payment.MarkProcessing(Now));
    }

    [Fact]
    public void FailedIsFinal()
    {
        var payment = NewPayment();
        payment.MarkProcessing(Now);
        payment.MarkFailed(Now);

        Assert.Throws<InvalidOperationException>(() => payment.MarkPaid(Now));
        Assert.Throws<InvalidOperationException>(() => payment.MarkUnknown(Now));
        Assert.Throws<InvalidOperationException>(() => payment.MarkProcessing(Now));
    }
}
