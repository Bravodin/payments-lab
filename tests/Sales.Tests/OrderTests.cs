using Sales.Api.Features.Orders;

namespace Sales.Tests;

public class OrderTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static CreateOrderRequest Request() => new(
        Guid.NewGuid(),
        [new CreateOrderItem("SKU-1", 2, 10.50m), new CreateOrderItem("SKU-2", 1, 5m)],
        26m,
        "BRL");

    [Fact]
    public void NewOrderIsPendingPaymentWithTotalFromItems()
    {
        var order = new Order(Guid.NewGuid(), "key-1", Request(), Now);

        Assert.Equal(OrderStatus.PendingPayment, order.Status);
        Assert.Equal(26m, order.Total);
        Assert.Equal(2, order.Items.Count);
        Assert.Equal(21m, order.Items[0].LineTotal);
    }

    [Fact]
    public void PendingPaymentCanBePaid()
    {
        var order = new Order(Guid.NewGuid(), "key-1", Request(), Now);

        order.MarkPaid(Now);

        Assert.Equal(OrderStatus.Paid, order.Status);
    }

    [Fact]
    public void PendingPaymentCanFailOrBeCancelled()
    {
        var failed = new Order(Guid.NewGuid(), "key-1", Request(), Now);
        var cancelled = new Order(Guid.NewGuid(), "key-2", Request(), Now);

        failed.MarkPaymentFailed(Now);
        cancelled.Cancel(Now);

        Assert.Equal(OrderStatus.PaymentFailed, failed.Status);
        Assert.Equal(OrderStatus.Cancelled, cancelled.Status);
    }

    [Fact]
    public void PaidOrderCannotBeCancelledOrFailed()
    {
        var order = new Order(Guid.NewGuid(), "key-1", Request(), Now);
        order.MarkPaid(Now);

        Assert.Throws<InvalidOperationException>(() => order.Cancel(Now));
        Assert.Throws<InvalidOperationException>(() => order.MarkPaymentFailed(Now));
    }

    [Fact]
    public void SameRequestIsRecognizedAndDifferentItemsAreNot()
    {
        var request = Request();
        var order = new Order(Guid.NewGuid(), "key-1", request, Now);

        Assert.True(order.IsSameRequest(request with { Items = [.. request.Items] }));
        Assert.False(order.IsSameRequest(request with { Items = [new CreateOrderItem("SKU-1", 3, 10.50m), new CreateOrderItem("SKU-2", 1, 5m)], Total = 36.50m }));
    }
}
