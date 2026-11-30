using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Orders.Outbox;

namespace Sales.Api.Features.Orders.Persistence;

public sealed class SqlOrderStore(SalesDbContext db) : IOrderStore
{
    private const int UniqueIndexViolation = 2601;
    private const int UniqueConstraintViolation = 2627;

    public async Task<(Order Order, bool Created)> GetOrAddAsync(Order order, OutboxMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(message);

        db.Orders.Add(order);
        db.OutboxMessages.Add(message);

        try
        {
            // Um único SaveChanges = uma transação: pedido e mensagem, ou nenhum dos dois.
            // Quem decide quem chegou primeiro é o índice único, não um SELECT antes.
            await db.SaveChangesAsync(cancellationToken);
            return (order, true);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: UniqueIndexViolation or UniqueConstraintViolation })
        {
            db.ChangeTracker.Clear();

            var existing = await db.Orders.SingleAsync(o => o.IdempotencyKey == order.IdempotencyKey, cancellationToken);

            // INSERT que deu certo mas cuja resposta se perdeu (retentativa do EF): a linha é nossa.
            return (existing, existing.Id == order.Id);
        }
    }

    public Task<Order?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id, cancellationToken);

    // Rastreado pelo EF: o UpdateAsync salva só se o rowversion não mudou desde esta leitura.
    public Task<Order?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Orders.SingleOrDefaultAsync(o => o.Id == id, cancellationToken);

    public async Task UpdateAsync(Order order, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);

        if (db.Entry(order).State == EntityState.Detached)
        {
            throw new InvalidOperationException($"Pedido {order.Id} não foi carregado por este store. Leia antes de atualizar.");
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
