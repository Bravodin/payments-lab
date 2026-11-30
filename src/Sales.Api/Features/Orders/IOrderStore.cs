using System.Collections.Concurrent;
using Sales.Api.Features.Orders.Outbox;

namespace Sales.Api.Features.Orders;

public interface IOrderStore
{
    // Atômico: grava o pedido novo E a mensagem do outbox, ou devolve o pedido que já
    // usa a mesma Idempotency-Key (sem gravar mensagem nenhuma).
    Task<(Order Order, bool Created)> GetOrAddAsync(Order order, OutboxMessage message, CancellationToken cancellationToken = default);

    Task<Order?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);

    // Lê para alterar e salvar com UpdateAsync (controle de concorrência pelo rowversion).
    Task<Order?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default);

    Task UpdateAsync(Order order, CancellationToken cancellationToken = default);
}

// Sem banco (testes e execução sem connection string): vale só dentro de um processo.
public sealed class InMemoryOrderStore(InMemoryOutboxStore outbox) : IOrderStore
{
    private readonly ConcurrentDictionary<string, Order> _byKey = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, Order> _byId = new();

    public Task<(Order Order, bool Created)> GetOrAddAsync(Order order, OutboxMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(message);

        var stored = _byKey.GetOrAdd(order.IdempotencyKey, order);
        var created = ReferenceEquals(stored, order);
        if (created)
        {
            _byId[order.Id] = order;
            outbox.Add(message);
        }

        return Task.FromResult((stored, created));
    }

    public Task<Order?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_byId.GetValueOrDefault(id));

    public Task<Order?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default) =>
        FindByIdAsync(id, cancellationToken);

    public Task UpdateAsync(Order order, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
