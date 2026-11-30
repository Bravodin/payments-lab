using System.Collections.Concurrent;

namespace Sales.Api.Features.Orders;

public interface IOrderStore
{
    // Atômico: grava o pedido novo ou devolve o que já usa a mesma Idempotency-Key.
    Task<(Order Order, bool Created)> GetOrAddAsync(Order order, CancellationToken cancellationToken = default);

    Task<Order?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task UpdateAsync(Order order, CancellationToken cancellationToken = default);
}

// Sem banco (testes e execução sem connection string): vale só dentro de um processo.
public sealed class InMemoryOrderStore : IOrderStore
{
    private readonly ConcurrentDictionary<string, Order> _byKey = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, Order> _byId = new();

    public Task<(Order Order, bool Created)> GetOrAddAsync(Order order, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);

        var stored = _byKey.GetOrAdd(order.IdempotencyKey, order);
        var created = ReferenceEquals(stored, order);
        if (created)
        {
            _byId[order.Id] = order;
        }

        return Task.FromResult((stored, created));
    }

    public Task<Order?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_byId.GetValueOrDefault(id));

    public Task UpdateAsync(Order order, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
