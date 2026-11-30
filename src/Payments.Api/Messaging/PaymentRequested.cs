using System.Text.Json;

namespace Payments.Api.Messaging;

// Contrato da mensagem que a Sales publica na fila payment-requests.
// Cópia do lado da Payments: os serviços combinam o JSON, não compartilham código.
public sealed record PaymentRequested(
    Guid OrderId,
    Guid CustomerId,
    decimal Amount,
    string Currency,
    string IdempotencyKey,
    DateTimeOffset RequestedAt)
{
    public const string Queue = "payment-requests";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // null = mensagem malformada (JSON inválido ou campos obrigatórios ausentes).
    public static PaymentRequested? TryParse(string json)
    {
        try
        {
            var message = JsonSerializer.Deserialize<PaymentRequested>(json, Json);
            return message is { OrderId: var id, Currency: not null, IdempotencyKey: not null } && id != Guid.Empty
                ? message
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}
