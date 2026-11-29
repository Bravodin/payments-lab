namespace Payments.Api.Features.Payments;

public class Payment
{
    public Payment(Guid id, string idempotencyKey, CreatePaymentRequest request, DateTimeOffset createdAt)
    {
        Id = id;
        IdempotencyKey = idempotencyKey;
        OrderId = request.OrderId;
        Amount = request.Amount;
        Currency = request.Currency;
        Status = PaymentStatus.Pending;
        CreatedAt = createdAt;
        UpdatedAt = createdAt;
    }

    private Payment() { } // Para ORM

    public Guid Id { get; private set; }

    public string IdempotencyKey { get; private set; } = string.Empty;

    public Guid OrderId { get; private set; }

    public decimal Amount { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public PaymentStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    // Última mudança de estado: a reconciliação usa para saber há quanto tempo está parado.
    public DateTimeOffset UpdatedAt { get; private set; }

    // Usado na repetição com a mesma Idempotency-Key: o corpo tem que ser o mesmo.
    public bool IsSameRequest(CreatePaymentRequest request) =>
        request.OrderId == OrderId && request.Amount == Amount && request.Currency == Currency;

    // A hora vem de fora (TimeProvider), para os testes controlarem o relógio.
    public void MarkProcessing(DateTimeOffset at) => TransitionTo(PaymentStatus.Processing, at, PaymentStatus.Pending);

    public void MarkUnknown(DateTimeOffset at) => TransitionTo(PaymentStatus.Unknown, at, PaymentStatus.Processing);

    // Unknown também pode ser resolvido pela reconciliação.
    public void MarkPaid(DateTimeOffset at) => TransitionTo(PaymentStatus.Paid, at, PaymentStatus.Processing, PaymentStatus.Unknown);

    public void MarkFailed(DateTimeOffset at) => TransitionTo(PaymentStatus.Failed, at, PaymentStatus.Processing, PaymentStatus.Unknown);

    private void TransitionTo(PaymentStatus next, DateTimeOffset at, params PaymentStatus[] allowedFrom)
    {
        if (!allowedFrom.Contains(Status))
        {
            throw new InvalidOperationException($"Pagamento {Id} não pode ir de {Status} para {next}.");
        }

        Status = next;
        UpdatedAt = at;
    }
}

public record CreatePaymentRequest(Guid OrderId, decimal Amount, string Currency);

public enum PaymentStatus
{
    Pending = 1,
    Processing = 2,
    Unknown = 3,
    Paid = 4,
    Failed = 5
}
