using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace Sales.Api.Features.Orders.Outbox;

public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public int BatchSize { get; set; } = 20;

    // Tempo que um lote fica reservado para este publicador.
    public TimeSpan LockDuration { get; set; } = TimeSpan.FromSeconds(30);

    // Espera após falha: dobra a cada tentativa, até este limite.
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(5);
}

// Uma rodada de publicação. Separado do worker para ser testado sem timer.
public sealed partial class OutboxProcessor(
    IOutboxStore store,
    IMessagePublisher publisher,
    TimeProvider time,
    IOptions<OutboxOptions> options,
    ILogger<OutboxProcessor> logger)
{
    private readonly OutboxOptions _options = options.Value;

    // Devolve quantas mensagens foram publicadas.
    public async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        var batch = await store.ClaimBatchAsync(_options.BatchSize, _options.LockDuration, time.GetUtcNow(), cancellationToken);
        var published = 0;

        foreach (var message in batch)
        {
            // Continua o trace de quem gravou a mensagem (ex.: o POST /orders).
            using var activity = StartPublishActivity(message);

            try
            {
                await publisher.PublishAsync(message, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                Telemetry.OutboxPublishFailures.Add(1, new KeyValuePair<string, object?>("type", message.Type));
                var retryAt = time.GetUtcNow() + RetryDelay(message.Attempts + 1);
                await store.MarkFailedAsync(message.Id, ex.Message, retryAt, cancellationToken);
                LogPublishFailed(message.Id, message.Type, message.Attempts + 1, retryAt, ex);
                continue;
            }

            // Se cair aqui (publicou, não marcou), a mensagem sai de novo depois:
            // o consumidor trata a duplicata pela chave de idempotência.
            await store.MarkPublishedAsync(message.Id, time.GetUtcNow(), cancellationToken);
            Telemetry.OutboxPublished.Add(1, new KeyValuePair<string, object?>("type", message.Type));
            published++;
        }

        return published;
    }

    // Span "Producer" filho do trace original; o envio do SDK do Service Bus vira filho dele e
    // leva o contexto na mensagem (Diagnostic-Id), que o consumidor do outro lado continua.
    private static Activity? StartPublishActivity(OutboxMessage message)
    {
        var name = $"outbox publish {message.Type}";
        var activity = ActivityContext.TryParse(message.TraceParent, null, out var parent)
            ? Telemetry.ActivitySource.StartActivity(name, ActivityKind.Producer, parent)
            : Telemetry.ActivitySource.StartActivity(name, ActivityKind.Producer);

        activity?.SetTag("messaging.destination.name", message.Destination);
        activity?.SetTag("messaging.message.id", message.Id.ToString());
        return activity;
    }

    private TimeSpan RetryDelay(int attempt)
    {
        var seconds = Math.Pow(2, Math.Min(attempt, 20));
        var delay = TimeSpan.FromSeconds(seconds);
        return delay < _options.MaxRetryDelay ? delay : _options.MaxRetryDelay;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Falha ao publicar a mensagem {MessageId} ({Type}), tentativa {Attempt}. Nova tentativa a partir de {RetryAt}.")]
    private partial void LogPublishFailed(Guid messageId, string type, int attempt, DateTimeOffset retryAt, Exception exception);
}

// Agendamento: uma rodada a cada PollInterval.
public sealed partial class OutboxPublisherWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxOptions> options,
    ILogger<OutboxPublisherWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.PollInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogRoundFailed(ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // A API está desligando.
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Falha na rodada do outbox.")]
    private partial void LogRoundFailed(Exception exception);
}
