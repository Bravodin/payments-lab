using Payments.Api.Messaging;

namespace Payments.Api.Features.Payments;

// Pedido de pagamento vindo da Sales (fila payment-requests).
// Usa o MESMO fluxo do POST /payments: a chave de idempotência da mensagem (order-<id>)
// garante que mensagem repetida não cobra de novo.
public sealed partial class PaymentRequestedHandler(
    CreatePaymentHandler payments,
    ILogger<PaymentRequestedHandler> logger) : IMessageHandler
{
    public async Task<MessageOutcome> HandleAsync(string messageId, string body, CancellationToken cancellationToken)
    {
        if (PaymentRequested.TryParse(body) is not { } request)
        {
            return MessageOutcome.DeadLettered("Mensagem malformada: JSON inválido ou campos obrigatórios ausentes.");
        }

        var result = await payments.HandleAsync(
            request.IdempotencyKey,
            new CreatePaymentRequest(request.OrderId, request.Amount, request.Currency));

        switch (result.Outcome)
        {
            case CreatePaymentOutcome.Created:
                Telemetry.TagIdempotency(request.IdempotencyKey, "created", request.OrderId, result.Payment!.Id);
                LogProcessed(request.OrderId, result.Payment!.Status);
                return MessageOutcome.Completed;

            // Repetição: o pagamento já existe (o resultado já foi ou será publicado). Nada a fazer.
            case CreatePaymentOutcome.Replayed:
                Telemetry.TagIdempotency(request.IdempotencyKey, "replayed", request.OrderId);
                LogDuplicate(messageId, request.OrderId);
                return MessageOutcome.Completed;

            // Dados inválidos ou chave reaproveitada com outro valor: tentar de novo não resolve.
            default:
                Telemetry.TagIdempotency(request.IdempotencyKey, "rejected", request.OrderId);
                return MessageOutcome.DeadLettered(result.Error ?? result.Outcome.ToString());
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Pedido de pagamento do pedido {OrderId} processado: {Status}.")]
    private partial void LogProcessed(Guid orderId, PaymentStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mensagem {MessageId} repetida para o pedido {OrderId}: ignorada (idempotência).")]
    private partial void LogDuplicate(string messageId, Guid orderId);
}
