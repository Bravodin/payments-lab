using Sales.Api.Features.Orders.Outbox;

namespace Sales.Api.Features.Orders;

// Resultado do pagamento vindo da Payments (fila payment-results): atualiza o pedido.
public sealed partial class PaymentResultHandler(
    IOrderStore orders,
    TimeProvider time,
    ILogger<PaymentResultHandler> logger) : IMessageHandler
{
    public async Task<MessageOutcome> HandleAsync(string messageId, string body, CancellationToken cancellationToken)
    {
        if (PaymentResult.TryParse(body) is not { } result)
        {
            return MessageOutcome.DeadLettered("Mensagem malformada: JSON inválido, campos ausentes ou status desconhecido.");
        }

        var order = await orders.GetForUpdateAsync(result.OrderId, cancellationToken);
        if (order is null)
        {
            // Pagamento sem pedido na Sales (ex.: criado direto pelo POST /payments). Não é nosso.
            LogUnknownOrder(result.OrderId, result.PaymentId);
            Telemetry.TagIdempotency(messageId, "unknown-order", result.OrderId, result.PaymentId);
            return MessageOutcome.Completed;
        }

        var target = result.Status == PaymentResult.Paid ? OrderStatus.Paid : OrderStatus.PaymentFailed;

        // Repetição: o pedido já está no estado do resultado.
        if (order.Status == target)
        {
            Telemetry.TagIdempotency(messageId, "replayed", order.Id, result.PaymentId);
            return MessageOutcome.Completed;
        }

        if (order.Status != OrderStatus.PendingPayment)
        {
            // Ex.: pedido cancelado e pagamento aprovado depois: precisa de estorno (fora do escopo).
            LogConflict(order.Id, order.Status, result.Status);
            Telemetry.TagIdempotency(messageId, "conflict", order.Id, result.PaymentId);
            return MessageOutcome.Completed;
        }

        if (target == OrderStatus.Paid)
        {
            order.MarkPaid(time.GetUtcNow());
        }
        else
        {
            order.MarkPaymentFailed(time.GetUtcNow());
        }

        // Conflito de concorrência (rowversion) vira exceção: a mensagem volta e é reprocessada.
        await orders.UpdateAsync(order, cancellationToken);
        Telemetry.OrderStatusChanges.Add(1, new KeyValuePair<string, object?>("status", order.Status.ToString()));
        LogApplied(order.Id, order.Status);
        Telemetry.TagIdempotency(messageId, "applied", order.Id, result.PaymentId);
        return MessageOutcome.Completed;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Pedido {OrderId} atualizado para {Status}.")]
    private partial void LogApplied(Guid orderId, OrderStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Resultado do pagamento {PaymentId} para pedido desconhecido {OrderId}: ignorado.")]
    private partial void LogUnknownOrder(Guid orderId, Guid paymentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pedido {OrderId} está {Status} e recebeu pagamento {PaymentStatus}: requer ação manual (ex.: estorno).")]
    private partial void LogConflict(Guid orderId, OrderStatus status, string paymentStatus);
}
