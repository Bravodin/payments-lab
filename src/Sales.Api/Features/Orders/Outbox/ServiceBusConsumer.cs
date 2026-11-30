using Azure.Messaging.ServiceBus;

namespace Sales.Api.Features.Orders.Outbox;

public enum MessageAction
{
    // Processada (ou já tinha sido): remove da fila.
    Complete,
    // Nunca vai funcionar (malformada, regra de negócio): vai para a dead-letter, sem travar a fila.
    DeadLetter
}

public sealed record MessageOutcome(MessageAction Action, string? Reason = null)
{
    public static MessageOutcome Completed { get; } = new(MessageAction.Complete);

    public static MessageOutcome DeadLettered(string reason) => new(MessageAction.DeadLetter, reason);
}

// Regra de negócio de uma mensagem, sem nada de Service Bus (testável sozinha).
// Exceção = erro passageiro (ex.: banco fora): a mensagem volta para a fila e é tentada de novo;
// depois de MaxDeliveryCount tentativas, o próprio Service Bus a manda para a dead-letter.
public interface IMessageHandler
{
    Task<MessageOutcome> HandleAsync(string messageId, string body, CancellationToken cancellationToken);
}

// Liga uma fila a um IMessageHandler.
public sealed partial class ServiceBusConsumerWorker<THandler>(
    ServiceBusClient client,
    IServiceScopeFactory scopeFactory,
    string queueName,
    ILogger<ServiceBusConsumerWorker<THandler>> logger) : BackgroundService
    where THandler : IMessageHandler
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var processor = client.CreateProcessor(queueName, new ServiceBusProcessorOptions
        {
            // Só tira da fila depois de processar: se o pod cair no meio, a mensagem volta.
            AutoCompleteMessages = false,
            MaxConcurrentCalls = 4
        });

        processor.ProcessMessageAsync += ProcessAsync;
        processor.ProcessErrorAsync += args =>
        {
            LogTransportError(queueName, args.ErrorSource.ToString(), args.Exception);
            return Task.CompletedTask;
        };

        await processor.StartProcessingAsync(stoppingToken);
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // A API está desligando.
        }

        await processor.StopProcessingAsync(CancellationToken.None);
    }

    private async Task ProcessAsync(ProcessMessageEventArgs args)
    {
        var message = args.Message;
        MessageOutcome outcome;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<THandler>();
            outcome = await handler.HandleAsync(message.MessageId, message.Body.ToString(), args.CancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Erro passageiro: devolve para a fila (nova tentativa, DeliveryCount + 1).
            LogRetry(queueName, message.MessageId, message.DeliveryCount, ex);
            await args.AbandonMessageAsync(message, cancellationToken: CancellationToken.None);
            return;
        }

        if (outcome.Action == MessageAction.DeadLetter)
        {
            LogDeadLettered(queueName, message.MessageId, outcome.Reason ?? "sem motivo");
            Telemetry.DeadLettered.Add(1, new KeyValuePair<string, object?>("queue", queueName));
            await args.DeadLetterMessageAsync(message, "Rejected", outcome.Reason, CancellationToken.None);
            return;
        }

        await args.CompleteMessageAsync(message, CancellationToken.None);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fila {Queue}: mensagem {MessageId} falhou (entrega {DeliveryCount}); volta para a fila.")]
    private partial void LogRetry(string queue, string messageId, int deliveryCount, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fila {Queue}: mensagem {MessageId} enviada para a dead-letter: {Reason}")]
    private partial void LogDeadLettered(string queue, string messageId, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Fila {Queue}: erro de transporte ({Source}).")]
    private partial void LogTransportError(string queue, string source, Exception exception);
}
