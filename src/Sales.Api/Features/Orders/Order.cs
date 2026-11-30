namespace Sales.Api.Features.Orders;

public enum OrderStatus
{
    PendingPayment = 1,
    Paid = 2,
    PaymentFailed = 3,
    Cancelled = 4
}

public sealed record CreateOrderItem(string Sku, int Quantity, decimal UnitPrice);

// O cliente envia o total que mostrou ao usuário; a API confere com a soma dos itens.
public sealed record CreateOrderRequest(Guid CustomerId, IReadOnlyList<CreateOrderItem> Items, decimal Total, string Currency);

public sealed class OrderItem
{
    public OrderItem(string sku, int quantity, decimal unitPrice)
    {
        Sku = sku;
        Quantity = quantity;
        UnitPrice = unitPrice;
    }

    private OrderItem() { } // Para ORM

    public string Sku { get; private set; } = string.Empty;

    public int Quantity { get; private set; }

    public decimal UnitPrice { get; private set; }

    public decimal LineTotal => Quantity * UnitPrice;
}

public class Order
{
    private readonly List<OrderItem> _items = [];

    public Order(Guid id, string idempotencyKey, CreateOrderRequest request, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(request);

        Id = id;
        IdempotencyKey = idempotencyKey;
        CustomerId = request.CustomerId;
        Currency = request.Currency;
        _items.AddRange(request.Items.Select(i => new OrderItem(i.Sku, i.Quantity, i.UnitPrice)));
        // O total gravado é sempre o calculado pelos itens, nunca o enviado pelo cliente.
        Total = _items.Sum(i => i.LineTotal);
        Status = OrderStatus.PendingPayment;
        CreatedAt = createdAt;
        UpdatedAt = createdAt;
    }

    private Order() { } // Para ORM

    public Guid Id { get; private set; }

    public string IdempotencyKey { get; private set; } = string.Empty;

    public Guid CustomerId { get; private set; }

    public IReadOnlyList<OrderItem> Items => _items;

    public decimal Total { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public OrderStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    // Repetição com a mesma Idempotency-Key: o corpo tem que ser o mesmo (itens na mesma ordem).
    public bool IsSameRequest(CreateOrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return request.CustomerId == CustomerId
            && request.Currency == Currency
            && request.Total == Total
            && request.Items.Count == _items.Count
            && request.Items.Zip(_items).All(pair =>
                pair.First.Sku == pair.Second.Sku
                && pair.First.Quantity == pair.Second.Quantity
                && pair.First.UnitPrice == pair.Second.UnitPrice);
    }

    // Resultado do pagamento (vai chegar pela mensagem da Payments, work item 50).
    public void MarkPaid(DateTimeOffset at) => TransitionTo(OrderStatus.Paid, at, OrderStatus.PendingPayment);

    public void MarkPaymentFailed(DateTimeOffset at) => TransitionTo(OrderStatus.PaymentFailed, at, OrderStatus.PendingPayment);

    // Só dá para cancelar antes do pagamento; depois, seria reembolso (fora do escopo).
    public void Cancel(DateTimeOffset at) => TransitionTo(OrderStatus.Cancelled, at, OrderStatus.PendingPayment);

    private void TransitionTo(OrderStatus next, DateTimeOffset at, params OrderStatus[] allowedFrom)
    {
        if (!allowedFrom.Contains(Status))
        {
            throw new InvalidOperationException($"Pedido {Id} não pode ir de {Status} para {next}.");
        }

        Status = next;
        UpdatedAt = at;
    }
}
