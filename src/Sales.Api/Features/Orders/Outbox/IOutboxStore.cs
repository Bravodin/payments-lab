using System.Collections.Concurrent;

namespace Sales.Api.Features.Orders.Outbox;

public interface IOutboxStore
{
    // Reserva até "max" mensagens pendentes por "lockFor": outro publicador não as pega nesse tempo.
    Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(int max, TimeSpan lockFor, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task MarkPublishedAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task MarkFailedAsync(Guid id, string reason, DateTimeOffset retryAt, CancellationToken cancellationToken = default);
}

// Sem banco (testes): guarda as mensagens em memória.
public sealed class InMemoryOutboxStore : IOutboxStore
{
    private readonly ConcurrentDictionary<Guid, OutboxMessage> _messages = new();
    private readonly Lock _claimLock = new();

    public IReadOnlyCollection<OutboxMessage> Messages => [.. _messages.Values];

    public void Add(OutboxMessage message) => _messages[message.Id] = message;

    public Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(int max, TimeSpan lockFor, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        lock (_claimLock)
        {
            IReadOnlyList<OutboxMessage> batch = [.. _messages.Values
                .Where(m => m.ProcessedAt is null && (m.LockedUntil is null || m.LockedUntil < now))
                .OrderBy(m => m.CreatedAt)
                .Take(max)];

            foreach (var message in batch)
            {
                message.Lock(now + lockFor);
            }

            return Task.FromResult(batch);
        }
    }

    public Task MarkPublishedAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        _messages[id].MarkPublished(at);
        return Task.CompletedTask;
    }

    public Task MarkFailedAsync(Guid id, string reason, DateTimeOffset retryAt, CancellationToken cancellationToken = default)
    {
        _messages[id].MarkFailed(reason, retryAt);
        return Task.CompletedTask;
    }
}
