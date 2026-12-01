using Microsoft.Extensions.Options;

namespace Analytics.Api.Features.Elt;

// Roda a carga a cada Elt:IntervalSeconds. Uma falha (banco serverless acordando, rede)
// só é registrada: a próxima rodada continua de onde a marca d'água parou.
public sealed partial class EltWorker(
    IServiceScopeFactory scopes,
    IOptions<EltOptions> options,
    ILogger<EltWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.IntervalSeconds)));
        var historyReady = options.Value.SyntheticHistoryDays <= 0;
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (!historyReady)
                {
                    await scope.ServiceProvider.GetRequiredService<SyntheticHistory>().EnsureAsync(stoppingToken);
                    historyReady = true;
                }

                await scope.ServiceProvider.GetRequiredService<EltJob>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // Qualquer falha de uma rodada não pode derrubar o worker.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Carga do warehouse falhou; a próxima rodada tenta de novo.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
