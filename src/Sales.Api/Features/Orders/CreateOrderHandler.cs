using Sales.Api.Features.Orders.Outbox;

namespace Sales.Api.Features.Orders;

public enum CreateOrderOutcome
{
    Created,
    Replayed,
    MissingKey,
    InvalidRequest,
    TotalMismatch,
    KeyReusedWithOtherBody
}

public sealed record CreateOrderResult(CreateOrderOutcome Outcome, Order? Order = null, string? Error = null);

public sealed class CreateOrderHandler(IOrderStore store, TimeProvider time)
{
    private const int MaxKeyLength = 100;
    private const int MaxItems = 100;
    private const int MaxSkuLength = 50;

    public async Task<CreateOrderResult> HandleAsync(string? idempotencyKey, CreateOrderRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > MaxKeyLength)
        {
            return new(CreateOrderOutcome.MissingKey, Error: $"O cabeçalho Idempotency-Key é obrigatório (até {MaxKeyLength} caracteres).");
        }

        if (Validate(request) is { } error)
        {
            return new(CreateOrderOutcome.InvalidRequest, Error: error);
        }

        var itemsTotal = request.Items.Sum(i => i.Quantity * i.UnitPrice);
        if (itemsTotal != request.Total)
        {
            return new(CreateOrderOutcome.TotalMismatch,
                Error: $"O total informado ({request.Total}) não confere com a soma dos itens ({itemsTotal}).");
        }

        var now = time.GetUtcNow();
        var newOrder = new Order(Guid.NewGuid(), idempotencyKey, request, now);

        // Pedido e pedido de pagamento gravados juntos (outbox): a mensagem sai depois, pelo publicador.
        var (order, created) = await store.GetOrAddAsync(newOrder, PaymentRequested.ToOutbox(newOrder, now), cancellationToken);

        if (created)
        {
            Telemetry.OrderStatusChanges.Add(1, new KeyValuePair<string, object?>("status", order.Status.ToString()));
            return new(CreateOrderOutcome.Created, order);
        }

        return order.IsSameRequest(request)
            ? new(CreateOrderOutcome.Replayed, order)
            : new(CreateOrderOutcome.KeyReusedWithOtherBody, Error: "Idempotency-Key já usada com outro conteúdo.");
    }

    private static string? Validate(CreateOrderRequest request)
    {
        if (request.CustomerId == Guid.Empty)
        {
            return "customerId é obrigatório.";
        }

        if (request.Items is null || request.Items.Count == 0)
        {
            return "O pedido precisa de pelo menos um item.";
        }

        if (request.Items.Count > MaxItems)
        {
            return $"O pedido aceita no máximo {MaxItems} itens.";
        }

        foreach (var item in request.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Sku) || item.Sku.Length > MaxSkuLength)
            {
                return $"Todo item precisa de sku (até {MaxSkuLength} caracteres).";
            }

            if (item.Quantity <= 0)
            {
                return $"Quantidade do item {item.Sku} deve ser maior que zero.";
            }

            if (item.UnitPrice <= 0 || decimal.Round(item.UnitPrice, 2) != item.UnitPrice)
            {
                return $"Preço do item {item.Sku} deve ser maior que zero, com até 2 casas decimais.";
            }
        }

        if (request.Items.GroupBy(i => i.Sku).Any(g => g.Count() > 1))
        {
            return "Cada sku deve aparecer uma vez só (some as quantidades).";
        }

        if (request.Currency is not { Length: 3 } || !request.Currency.All(char.IsAsciiLetterUpper))
        {
            return "currency deve ter 3 letras maiúsculas (ex.: BRL).";
        }

        return null;
    }
}
