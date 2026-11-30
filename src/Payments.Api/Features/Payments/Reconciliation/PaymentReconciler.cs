using Microsoft.Extensions.Options;
using Payments.Api.Messaging;

namespace Payments.Api.Features.Payments.Reconciliation;

// Resolve pagamentos sem resultado final consultando o provedor.
// Separado do worker para poder ser chamado e testado sem timer.
public sealed partial class PaymentReconciler(
    IPaymentStore store,
    IPaymentProvider provider,
    TimeProvider time,
    IOptions<ReconciliationOptions> options,
    ILogger<PaymentReconciler> logger)
{
    private readonly ReconciliationOptions _options = options.Value;

    // Devolve quantos pagamentos chegaram a Paid ou Failed nesta rodada.
    public async Task<int> ReconcileAsync(CancellationToken cancellationToken)
    {
        var stale = await store.ListStaleAsync(time.GetUtcNow() - _options.StaleAfter, cancellationToken);

        // Para o painel e o alerta: quantos estão parados e há quanto tempo está o mais antigo.
        var measuredAt = time.GetUtcNow();
        Telemetry.ReportStalePayments(stale.Count, stale.Count == 0 ? TimeSpan.Zero : measuredAt - stale.Min(p => p.UpdatedAt));
        var resolved = 0;

        foreach (var payment in stale)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (await ReconcileOneAsync(payment, cancellationToken))
                {
                    resolved++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Um pagamento com problema não pode travar os outros.
                LogReconcileFailed(payment.Id, ex);
            }
        }

        return resolved;
    }

    private async Task<bool> ReconcileOneAsync(Payment payment, CancellationToken cancellationToken)
    {
        // Parado em Processing: o pod que cobrava provavelmente morreu.
        if (payment.Status == PaymentStatus.Processing)
        {
            payment.MarkUnknown(time.GetUtcNow());
            await store.UpdateAsync(payment, cancellationToken: cancellationToken);
        }

        var providerStatus = await GetProviderStatusAsync(payment, cancellationToken);
        var now = time.GetUtcNow();

        switch (providerStatus)
        {
            case ProviderChargeStatus.Paid:
                payment.MarkPaid(now);
                break;

            case ProviderChargeStatus.Failed:
                payment.MarkFailed(now);
                break;

            // Se o provedor não conhece a cobrança depois do prazo, ninguém foi cobrado.
            // Antes do prazo, a cobrança ainda pode estar chegando ao provedor.
            case ProviderChargeStatus.NotFound when now - payment.CreatedAt >= _options.NotFoundFailAfter:
                LogNotFoundMarkedFailed(payment.Id, _options.NotFoundFailAfter);
                payment.MarkFailed(now);
                break;

            // Pending, NotFound dentro do prazo ou provedor sem resposta:
            // continua Unknown e é consultado de novo na próxima rodada.
            default:
                return false;
        }

        // Resolvido depois de Unknown: a Sales também precisa ficar sabendo (mesma transação).
        await store.UpdateAsync(payment, PaymentResult.ToOutbox(payment, now), cancellationToken);
        Telemetry.PaymentStatusChanges.Add(1, new KeyValuePair<string, object?>("status", payment.Status.ToString()));
        LogResolved(payment.Id, payment.Status);
        return true;
    }

    // null = provedor fora do ar, timeout ou erro.
    private async Task<ProviderChargeStatus?> GetProviderStatusAsync(Payment payment, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.ProviderTimeout);

        try
        {
            return await provider.GetStatusAsync(payment.Id, timeout.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogProviderUnavailable(payment.Id, ex);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Pagamento {PaymentId} reconciliado como {Status}.")]
    private partial void LogResolved(Guid paymentId, PaymentStatus status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pagamento {PaymentId} não encontrado no provedor após {Deadline}: marcado como Failed.")]
    private partial void LogNotFoundMarkedFailed(Guid paymentId, TimeSpan deadline);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Provedor indisponível ao consultar o pagamento {PaymentId}. Continua Unknown.")]
    private partial void LogProviderUnavailable(Guid paymentId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Falha ao reconciliar o pagamento {PaymentId}.")]
    private partial void LogReconcileFailed(Guid paymentId, Exception exception);
}
