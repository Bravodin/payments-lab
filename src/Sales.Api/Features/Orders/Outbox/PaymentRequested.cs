using System.Text.Json;

namespace Sales.Api.Features.Orders.Outbox;

// Contrato da mensagem para a Payments (fila payment-requests).
// A Payments tem a própria cópia deste contrato: os serviços combinam o JSON, não compartilham código.
public sealed record PaymentRequested(
    Guid OrderId,
    Guid CustomerId,
    decimal Amount,
    string Currency,
    // Estável por pedido: se a mensagem chegar duas vezes, a Payments cobra uma vez só.
    string IdempotencyKey,
    DateTimeOffset RequestedAt)
{
    public const string MessageType = "PaymentRequested";
    public const string Destination = "payment-requests";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static OutboxMessage ToOutbox(Order order, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(order);

        var message = new PaymentRequested(order.Id, order.CustomerId, order.Total, order.Currency, $"order-{order.Id}", at);
        return new OutboxMessage(Guid.NewGuid(), MessageType, Destination, JsonSerializer.Serialize(message, Json), at);
    }

    public static PaymentRequested FromJson(string json) =>
        JsonSerializer.Deserialize<PaymentRequested>(json, Json) ?? throw new InvalidOperationException("Mensagem vazia.");
}
