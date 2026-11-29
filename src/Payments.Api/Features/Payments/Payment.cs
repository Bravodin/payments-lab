namespace Payments.Api.Features.Payments;

public class Payment
{
    public Payment(Guid id, string idempotencyKey, CreatePaymentRequest request)
    {
        Id = id;
        IdempotencyKey = idempotencyKey;
        OrderId = request.OrderId;
        Amount = request.Amount;
        Currency = request.Currency;
        Status = PaymentStatus.Pending;
    }

    private Payment() { } // Para ORM

    public Guid Id { get; private set; }

    public string IdempotencyKey { get; private set; } = string.Empty;

    public Guid OrderId { get; private set; }

    public decimal Amount { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public PaymentStatus Status { get; private set; }

    // Usado na repetição com a mesma Idempotency-Key: o corpo tem que ser o mesmo.
    public bool IsSameRequest(CreatePaymentRequest request) =>
        request.OrderId == OrderId && request.Amount == Amount && request.Currency == Currency;

    public void MarkProcessing() => TransitionTo(PaymentStatus.Processing, PaymentStatus.Pending);

    public void MarkUnknown() => TransitionTo(PaymentStatus.Unknown, PaymentStatus.Processing);

    // Unknown também pode ser resolvido pela reconciliação.
    public void MarkPaid() => TransitionTo(PaymentStatus.Paid, PaymentStatus.Processing, PaymentStatus.Unknown);

    public void MarkFailed() => TransitionTo(PaymentStatus.Failed, PaymentStatus.Processing, PaymentStatus.Unknown);

    private void TransitionTo(PaymentStatus next, params PaymentStatus[] allowedFrom)
    {
        if (!allowedFrom.Contains(Status))
        {
            throw new InvalidOperationException($"Pagamento {Id} não pode ir de {Status} para {next}.");
        }

        Status = next;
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
