using Microsoft.EntityFrameworkCore;
using Payments.Api.Features.Payments;
using Payments.Api.Features.Payments.Persistence;
using Payments.Api.Messaging;

namespace Payments.Tests.Sql;

[Collection(SqlServerTests.Name)]
public sealed class SqlPaymentOutboxTests(SqlServerFixture sql)
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task FinalStatusAndResultMessageAreSavedTogether()
    {
        var id = await AddUnknownPaymentAsync();

        await using (var db = sql.CreateContext())
        {
            var payment = await db.Payments.SingleAsync(p => p.Id == id);
            payment.MarkPaid(Now);
            await new SqlPaymentStore(db).UpdateAsync(payment, PaymentResult.ToOutbox(payment, Now));
        }

        await using var check = sql.CreateContext();
        Assert.Equal(PaymentStatus.Paid, (await check.Payments.SingleAsync(p => p.Id == id)).Status);
        var message = await check.OutboxMessages.SingleAsync(m => m.Id == id);
        Assert.Equal(PaymentResult.Completed, message.Type);
    }

    [Fact]
    public async Task ConcurrencyConflictSavesNeitherStatusNorMessage()
    {
        var id = await AddUnknownPaymentAsync();

        await using var dbA = sql.CreateContext();
        await using var dbB = sql.CreateContext();
        var paymentA = await dbA.Payments.SingleAsync(p => p.Id == id);
        var paymentB = await dbB.Payments.SingleAsync(p => p.Id == id);

        // A (ex.: reconciliação em um pod) resolve como Failed, sem mensagem (só para o teste).
        paymentA.MarkFailed(Now);
        await new SqlPaymentStore(dbA).UpdateAsync(paymentA);

        // B leu a versão antiga: falha, e a mensagem dele não pode ficar gravada.
        paymentB.MarkPaid(Now);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            new SqlPaymentStore(dbB).UpdateAsync(paymentB, PaymentResult.ToOutbox(paymentB, Now)));

        await using var check = sql.CreateContext();
        Assert.False(await check.OutboxMessages.AnyAsync(m => m.Id == id));
    }

    private async Task<Guid> AddUnknownPaymentAsync()
    {
        var payment = new Payment(Guid.NewGuid(), $"test-{Guid.NewGuid():N}", new CreatePaymentRequest(Guid.NewGuid(), 10m, "BRL"), Now);
        payment.MarkProcessing(Now);
        payment.MarkUnknown(Now);

        await using var db = sql.CreateContext();
        await new SqlPaymentStore(db).GetOrAddAsync(payment);
        return payment.Id;
    }
}
