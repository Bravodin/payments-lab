using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Payments.Api.Messaging;

namespace Payments.Api.Features.Payments.Persistence;

// Scoped: um DbContext por requisição (ou por rodada da reconciliação).
public sealed class SqlPaymentStore(PaymentsDbContext db) : IPaymentStore
{
    // Erros do SQL Server para violação de índice único / chave primária.
    private const int UniqueIndexViolation = 2601;
    private const int UniqueConstraintViolation = 2627;

    public async Task<(Payment Payment, bool Created)> GetOrAddAsync(Payment payment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payment);

        db.Payments.Add(payment);

        try
        {
            // Sem "SELECT antes": quem decide quem chegou primeiro é o índice único.
            await db.SaveChangesAsync(cancellationToken);
            return (payment, true);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Outra requisição (talvez em outro pod) gravou a mesma chave antes.
            db.Entry(payment).State = EntityState.Detached;

            var existing = await db.Payments
                .SingleAsync(p => p.IdempotencyKey == payment.IdempotencyKey, cancellationToken);

            // Se o INSERT deu certo mas a resposta se perdeu e o EF repetiu o comando,
            // a linha existente é a nossa: continua sendo "criado por esta requisição".
            return (existing, existing.Id == payment.Id);
        }
    }

    public async Task UpdateAsync(Payment payment, OutboxMessage? message = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payment);

        if (db.Entry(payment).State == EntityState.Detached)
        {
            throw new InvalidOperationException(
                $"Pagamento {payment.Id} não foi carregado por este store. Leia antes de atualizar.");
        }

        if (message is not null)
        {
            db.OutboxMessages.Add(message);
        }

        // Um SaveChanges = uma transação: novo estado e mensagem, ou nenhum dos dois.
        // Lança DbUpdateConcurrencyException se outra pessoa alterou a linha desde a leitura.
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<Payment?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Payments.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Payment>> ListStaleAsync(DateTimeOffset updatedBefore, CancellationToken cancellationToken = default) =>
        await db.Payments
            .Where(p => (p.Status == PaymentStatus.Processing || p.Status == PaymentStatus.Unknown)
                        && p.UpdatedAt < updatedBefore)
            .OrderBy(p => p.UpdatedAt)
            .ToListAsync(cancellationToken);

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException { Number: UniqueIndexViolation or UniqueConstraintViolation };
}
