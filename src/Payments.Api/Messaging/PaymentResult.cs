using System.Text.Json;
using Payments.Api.Features.Payments;

namespace Payments.Api.Messaging;

// Resultado final de um pagamento, publicado na fila payment-results para a Sales.
// Só existe para Paid e Failed: Unknown não é resultado (a reconciliação resolve depois).
public sealed record PaymentResult(
    Guid PaymentId,
    Guid OrderId,
    string Status,
    decimal Amount,
    string Currency,
    DateTimeOffset CompletedAt)
{
    public const string Queue = "payment-results";
    public const string Completed = "PaymentCompleted";
    public const string Failed = "PaymentFailed";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static OutboxMessage ToOutbox(Payment payment, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(payment);

        var type = payment.Status switch
        {
            PaymentStatus.Paid => Completed,
            PaymentStatus.Failed => Failed,
            _ => throw new InvalidOperationException($"Pagamento {payment.Id} ainda não tem resultado final ({payment.Status}).")
        };

        var result = new PaymentResult(payment.Id, payment.OrderId, payment.Status.ToString(), payment.Amount, payment.Currency, at);

        // Id determinístico por pagamento: se o resultado for gravado de novo, o MessageId é o mesmo.
        return new OutboxMessage(payment.Id, type, Queue, JsonSerializer.Serialize(result, Json), at);
    }

    public static PaymentResult FromJson(string json) =>
        JsonSerializer.Deserialize<PaymentResult>(json, Json) ?? throw new InvalidOperationException("Mensagem vazia.");
}
