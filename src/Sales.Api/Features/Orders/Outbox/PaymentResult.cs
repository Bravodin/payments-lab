using System.Text.Json;

namespace Sales.Api.Features.Orders.Outbox;

// Contrato da mensagem que a Payments publica na fila payment-results.
// Cópia do lado da Sales: os serviços combinam o JSON, não compartilham código.
public sealed record PaymentResult(
    Guid PaymentId,
    Guid OrderId,
    string Status,
    decimal Amount,
    string Currency,
    DateTimeOffset CompletedAt)
{
    public const string Queue = "payment-results";
    public const string Paid = "Paid";
    public const string Failed = "Failed";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // null = mensagem malformada (JSON inválido, campos ausentes ou status desconhecido).
    public static PaymentResult? TryParse(string json)
    {
        try
        {
            var result = JsonSerializer.Deserialize<PaymentResult>(json, Json);
            return result is { OrderId: var id, Status: Paid or Failed } && id != Guid.Empty ? result : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}
