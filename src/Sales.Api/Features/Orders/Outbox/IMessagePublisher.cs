using System.Collections.Concurrent;
using Azure.Messaging.ServiceBus;

namespace Sales.Api.Features.Orders.Outbox;

public interface IMessagePublisher
{
    Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken);
}

public sealed class ServiceBusMessagePublisher(ServiceBusClient client) : IMessagePublisher, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, ServiceBusSender> _senders = new(StringComparer.Ordinal);

    public async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var sender = _senders.GetOrAdd(message.Destination, client.CreateSender);
        var serviceBusMessage = new ServiceBusMessage(BinaryData.FromString(message.Payload))
        {
            // Mesmo id em todo reenvio: o consumidor (e a detecção de duplicadas) reconhece a repetição.
            MessageId = message.Id.ToString(),
            ContentType = "application/json",
            Subject = message.Type
        };

        await sender.SendMessageAsync(serviceBusMessage, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var sender in _senders.Values)
        {
            await sender.DisposeAsync();
        }
    }
}
