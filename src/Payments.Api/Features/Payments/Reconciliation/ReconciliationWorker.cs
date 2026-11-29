using Microsoft.Extensions.Options;

namespace Payments.Api.Features.Payments.Reconciliation;

// Só o agendamento: a cada intervalo, roda uma rodada de reconciliação.
// Com banco e vários pods, cada pod rodaria o seu; aí vai ser preciso
// garantir que dois pods não peguem o mesmo pagamento (lock ou lease).
public sealed partial class ReconciliationWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<ReconciliationOptions> options,
    ILogger<ReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.Interval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // A API está desligando.
        }
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var reconciler = scope.ServiceProvider.GetRequiredService<PaymentReconciler>();

            var resolved = await reconciler.ReconcileAsync(stoppingToken);
            if (resolved > 0)
            {
                LogRoundFinished(resolved);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Uma rodada com erro não pode derrubar a API: tenta de novo no próximo intervalo.
            LogRoundFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Reconciliação concluída: {Resolved} pagamento(s) resolvido(s).")]
    private partial void LogRoundFinished(int resolved);

    [LoggerMessage(Level = LogLevel.Error, Message = "Falha na rodada de reconciliação.")]
    private partial void LogRoundFailed(Exception exception);
}
