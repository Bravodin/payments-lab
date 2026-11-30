using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Orders.Outbox;

namespace Sales.Api.Features.Orders.Persistence;

public sealed class SqlOutboxStore(SalesDbContext db) : IOutboxStore
{
    // Reserva atômica de um lote. Com vários pods publicando:
    // - UPDLOCK: quem leu a linha a trava até o UPDATE;
    // - READPAST: outro publicador PULA as linhas travadas em vez de esperar;
    // resultado: cada mensagem pendente é reservada por um publicador só.
    private const string ClaimSql = """
        WITH next AS (
            SELECT TOP (@max) Id, LockedUntil
            FROM dbo.OutboxMessages WITH (UPDLOCK, READPAST, ROWLOCK)
            WHERE ProcessedAt IS NULL AND (LockedUntil IS NULL OR LockedUntil < @now)
            ORDER BY CreatedAt
        )
        UPDATE next SET LockedUntil = @until
        OUTPUT inserted.Id AS Value;
        """;

    public async Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(int max, TimeSpan lockFor, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var ids = await db.Database
            .SqlQueryRaw<Guid>(
                ClaimSql,
                new SqlParameter("@max", max),
                new SqlParameter("@now", now),
                new SqlParameter("@until", now + lockFor))
            .ToListAsync(cancellationToken);

        if (ids.Count == 0)
        {
            return [];
        }

        return await db.OutboxMessages
            .AsNoTracking()
            .Where(m => ids.Contains(m.Id))
            .OrderBy(m => m.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public Task MarkPublishedAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        db.OutboxMessages
            .Where(m => m.Id == id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(m => m.ProcessedAt, at)
                .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
                .SetProperty(m => m.LastError, (string?)null), cancellationToken);

    public Task MarkFailedAsync(Guid id, string reason, DateTimeOffset retryAt, CancellationToken cancellationToken = default)
    {
        var truncated = reason.Length > 1000 ? reason[..1000] : reason;
        return db.OutboxMessages
            .Where(m => m.Id == id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(m => m.Attempts, m => m.Attempts + 1)
                .SetProperty(m => m.LastError, truncated)
                .SetProperty(m => m.LockedUntil, retryAt), cancellationToken);
    }
}
