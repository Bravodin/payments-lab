using Microsoft.EntityFrameworkCore;
using Payments.Api.Features.Payments;
using Payments.Api.Features.Payments.Persistence;

namespace Payments.Tests.Sql;

[Collection(SqlServerTests.Name)]
public sealed class SqlPaymentStoreTests(SqlServerFixture sql)
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ConcurrentInsertsWithSameKeyCreateOnePayment()
    {
        var key = NewKey();
        var request = NewRequest();

        // Cada tarefa tem o seu DbContext: simula pods diferentes gravando ao mesmo tempo.
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var db = sql.CreateContext();
            var (payment, created) = await new SqlPaymentStore(db).GetOrAddAsync(NewPayment(key, request));
            return (payment.Id, created);
        }));

        Assert.Single(results, r => r.created);
        Assert.Single(results.Select(r => r.Id).Distinct());

        await using var check = sql.CreateContext();
        Assert.Equal(1, await check.Payments.CountAsync(p => p.IdempotencyKey == key));
    }

    [Fact]
    public async Task SameKeyAfterRestartReturnsExistingPayment()
    {
        var key = NewKey();
        var request = NewRequest();

        Guid originalId;
        await using (var before = sql.CreateContext())
        {
            (var original, _) = await new SqlPaymentStore(before).GetOrAddAsync(NewPayment(key, request));
            originalId = original.Id;
        }

        // Novo DbContext = API reiniciada: nada em memória, só o que está no banco.
        await using var after = sql.CreateContext();
        var (payment, created) = await new SqlPaymentStore(after).GetOrAddAsync(NewPayment(key, request));

        Assert.False(created);
        Assert.Equal(originalId, payment.Id);
        Assert.True(payment.IsSameRequest(request));
    }

    [Fact]
    public async Task ConcurrentUpdateOfSamePaymentFailsInsteadOfOverwriting()
    {
        var id = await AddAsync(PaymentStatus.Unknown);

        await using var dbA = sql.CreateContext();
        await using var dbB = sql.CreateContext();
        var paymentA = await dbA.Payments.SingleAsync(p => p.Id == id);
        var paymentB = await dbB.Payments.SingleAsync(p => p.Id == id);

        // A (ex.: reconciliação num pod) salva primeiro.
        paymentA.MarkPaid(Now);
        await new SqlPaymentStore(dbA).UpdateAsync(paymentA);

        // B leu a versão antiga: o UPDATE não pode sobrescrever o que A gravou.
        paymentB.MarkFailed(Now);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => new SqlPaymentStore(dbB).UpdateAsync(paymentB));

        await using var check = sql.CreateContext();
        Assert.Equal(PaymentStatus.Paid, (await check.Payments.SingleAsync(p => p.Id == id)).Status);
    }

    [Fact]
    public async Task ListStaleReturnsOnlyOldProcessingAndUnknown()
    {
        var old = Now.AddHours(-1);
        var staleProcessing = await AddAsync(PaymentStatus.Processing, old);
        var staleUnknown = await AddAsync(PaymentStatus.Unknown, old);
        var recentUnknown = await AddAsync(PaymentStatus.Unknown, Now);
        var oldPaid = await AddAsync(PaymentStatus.Paid, old);
        var oldFailed = await AddAsync(PaymentStatus.Failed, old);
        var oldPending = await AddAsync(PaymentStatus.Pending, old);

        await using var db = sql.CreateContext();
        var stale = (await new SqlPaymentStore(db).ListStaleAsync(Now.AddMinutes(-5))).Select(p => p.Id).ToList();

        Assert.Contains(staleProcessing, stale);
        Assert.Contains(staleUnknown, stale);
        Assert.DoesNotContain(recentUnknown, stale);
        Assert.DoesNotContain(oldPaid, stale);
        Assert.DoesNotContain(oldFailed, stale);
        Assert.DoesNotContain(oldPending, stale);
    }

    [Fact]
    public async Task StalePaymentsCanBeUpdatedThroughTheSameStore()
    {
        // Fluxo da reconciliação: lista, altera e salva com o mesmo store.
        var id = await AddAsync(PaymentStatus.Unknown, Now.AddHours(-1));

        await using (var db = sql.CreateContext())
        {
            var store = new SqlPaymentStore(db);
            var payment = (await store.ListStaleAsync(Now)).Single(p => p.Id == id);
            payment.MarkPaid(Now);
            await store.UpdateAsync(payment);
        }

        await using var check = sql.CreateContext();
        Assert.Equal(PaymentStatus.Paid, (await new SqlPaymentStore(check).FindByIdAsync(id))!.Status);
    }

    [Fact]
    public async Task PersistsAllFields()
    {
        var request = new CreatePaymentRequest(Guid.NewGuid(), 1234.56m, "USD");
        var payment = NewPayment(NewKey(), request);

        await using (var db = sql.CreateContext())
        {
            await new SqlPaymentStore(db).GetOrAddAsync(payment);
        }

        await using var check = sql.CreateContext();
        var loaded = await new SqlPaymentStore(check).FindByIdAsync(payment.Id);

        Assert.NotNull(loaded);
        Assert.Equal(payment.IdempotencyKey, loaded.IdempotencyKey);
        Assert.Equal(request.OrderId, loaded.OrderId);
        Assert.Equal(1234.56m, loaded.Amount);
        Assert.Equal("USD", loaded.Currency);
        Assert.Equal(PaymentStatus.Pending, loaded.Status);
        Assert.Equal(Now, loaded.CreatedAt);
        Assert.Equal(Now, loaded.UpdatedAt);
    }

    [Fact]
    public async Task DatabaseHasRequiredIndexes()
    {
        await using var db = sql.CreateContext();

        var indexes = await db.Database.SqlQueryRaw<string>(
            """
            SELECT i.name + ':' + CASE WHEN i.is_unique = 1 THEN 'unique' ELSE 'nonunique' END AS Value
            FROM sys.indexes i
            WHERE i.object_id = OBJECT_ID('dbo.Payments') AND i.name IS NOT NULL
            """).ToListAsync();

        Assert.Contains("IX_Payments_IdempotencyKey:unique", indexes);
        Assert.Contains("IX_Payments_Status_UpdatedAt:nonunique", indexes);
    }

    // Grava um pagamento já no estado pedido, com a data de última mudança indicada.
    private async Task<Guid> AddAsync(PaymentStatus status, DateTimeOffset? at = null)
    {
        var when = at ?? Now;
        var payment = new Payment(Guid.NewGuid(), NewKey(), NewRequest(), when);

        if (status != PaymentStatus.Pending)
        {
            payment.MarkProcessing(when);
        }

        switch (status)
        {
            case PaymentStatus.Unknown:
                payment.MarkUnknown(when);
                break;
            case PaymentStatus.Paid:
                payment.MarkPaid(when);
                break;
            case PaymentStatus.Failed:
                payment.MarkFailed(when);
                break;
        }

        await using var db = sql.CreateContext();
        await new SqlPaymentStore(db).GetOrAddAsync(payment);
        return payment.Id;
    }

    private static Payment NewPayment(string key, CreatePaymentRequest request) => new(Guid.NewGuid(), key, request, Now);

    private static CreatePaymentRequest NewRequest() => new(Guid.NewGuid(), 100m, "BRL");

    // Chaves únicas por teste: todos compartilham o mesmo banco.
    private static string NewKey() => $"test-{Guid.NewGuid():N}";
}
