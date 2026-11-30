using Microsoft.Extensions.Logging.Abstractions;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Orders.Outbox;

namespace Sales.Tests;

public class PaymentResultHandlerTests
{
    private readonly InMemoryOrderStore _orders = new(new InMemoryOutboxStore());
    private readonly PaymentResultHandler _handler;

    public PaymentResultHandlerTests() =>
        _handler = new PaymentResultHandler(_orders, TimeProvider.System, NullLogger<PaymentResultHandler>.Instance);

    [Theory]
    [InlineData(PaymentResult.Paid, OrderStatus.Paid)]
    [InlineData(PaymentResult.Failed, OrderStatus.PaymentFailed)]
    public async Task ResultUpdatesPendingOrder(string paymentStatus, OrderStatus expected)
    {
        var order = await AddOrderAsync();

        var outcome = await _handler.HandleAsync("msg-1", Result(order.Id, paymentStatus), CancellationToken.None);

        Assert.Equal(MessageAction.Complete, outcome.Action);
        Assert.Equal(expected, order.Status);
    }

    [Fact]
    public async Task DuplicateResultIsIgnored()
    {
        var order = await AddOrderAsync();
        await _handler.HandleAsync("msg-1", Result(order.Id, PaymentResult.Paid), CancellationToken.None);
        var updatedAt = order.UpdatedAt;

        var outcome = await _handler.HandleAsync("msg-1", Result(order.Id, PaymentResult.Paid), CancellationToken.None);

        Assert.Equal(MessageAction.Complete, outcome.Action);
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Equal(updatedAt, order.UpdatedAt);
    }

    [Fact]
    public async Task ResultForUnknownOrderIsIgnored()
    {
        var outcome = await _handler.HandleAsync("msg-1", Result(Guid.NewGuid(), PaymentResult.Paid), CancellationToken.None);

        Assert.Equal(MessageAction.Complete, outcome.Action);
    }

    [Fact]
    public async Task PaymentForCancelledOrderDoesNotChangeIt()
    {
        var order = await AddOrderAsync();
        order.Cancel(DateTimeOffset.UtcNow);

        var outcome = await _handler.HandleAsync("msg-1", Result(order.Id, PaymentResult.Paid), CancellationToken.None);

        // Não "ressuscita" o pedido: fica registrado no log para ação manual (estorno).
        Assert.Equal(MessageAction.Complete, outcome.Action);
        Assert.Equal(OrderStatus.Cancelled, order.Status);
    }

    [Theory]
    [InlineData("isto não é json")]
    [InlineData("{}")]
    [InlineData("{\"orderId\":\"7b1e2c3d-4f5a-4b6c-8d9e-0f1a2b3c4d5e\",\"status\":\"Unknown\"}")]
    public async Task MalformedResultGoesToDeadLetter(string body)
    {
        var outcome = await _handler.HandleAsync("msg-1", body, CancellationToken.None);

        Assert.Equal(MessageAction.DeadLetter, outcome.Action);
    }

    private async Task<Order> AddOrderAsync()
    {
        var order = new Order(Guid.NewGuid(), Guid.NewGuid().ToString(),
            new CreateOrderRequest(Guid.NewGuid(), [new CreateOrderItem("SKU-1", 1, 10m)], 10m, "BRL"),
            DateTimeOffset.UtcNow);
        await _orders.GetOrAddAsync(order, PaymentRequested.ToOutbox(order, DateTimeOffset.UtcNow));
        return order;
    }

    private static string Result(Guid orderId, string status) =>
        new PaymentResult(Guid.NewGuid(), orderId, status, 10m, "BRL", DateTimeOffset.UtcNow).ToJson();
}
