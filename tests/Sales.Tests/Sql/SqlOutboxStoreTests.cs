using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Orders.Outbox;
using Sales.Api.Features.Orders.Persistence;

namespace Sales.Tests.Sql;

[Collection(SqlServerTests.Name)]
public sealed class SqlOutboxStoreTests(SqlServerFixture sql)
{
    // Datas bem no futuro, para não misturar com mensagens dos outros testes da coleção.
    private static readonly DateTimeOffset Base = new(2090, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OrderAndMessageAreSavedTogether()
    {
        var (order, message) = NewOrderAndMessage(Base);

        await using (var db = sql.CreateContext())
        {
            await new SqlOrderStore(db).GetOrAddAsync(order, message);
        }

        await using var check = sql.CreateContext();
        Assert.True(await check.Orders.AnyAsync(o => o.Id == order.Id));
        Assert.True(await check.OutboxMessages.AnyAsync(m => m.Id == message.Id));
    }

    [Fact]
    public async Task DuplicateKeySavesNeitherOrderNorMessage()
    {
        var (order, message) = NewOrderAndMessage(Base);
        await using (var db = sql.CreateContext())
        {
            await new SqlOrderStore(db).GetOrAddAsync(order, message);
        }

        // Mesma chave: o INSERT do pedido falha no índice único e a mensagem vai junto (rollback).
        var duplicate = new Order(Guid.NewGuid(), order.IdempotencyKey, Request(), Base);
        var duplicateMessage = PaymentRequested.ToOutbox(duplicate, Base);
        await using (var db = sql.CreateContext())
        {
            var (_, created) = await new SqlOrderStore(db).GetOrAddAsync(duplicate, duplicateMessage);
            Assert.False(created);
        }

        await using var check = sql.CreateContext();
        Assert.False(await check.OutboxMessages.AnyAsync(m => m.Id == duplicateMessage.Id));
    }

    [Fact]
    public async Task ConcurrentPublishersNeverClaimTheSameMessage()
    {
        var now = Base.AddYears(1);
        var ids = new HashSet<Guid>();
        for (var i = 0; i < 30; i++)
        {
            var (order, message) = NewOrderAndMessage(now.AddSeconds(i));
            await using var db = sql.CreateContext();
            await new SqlOrderStore(db).GetOrAddAsync(order, message);
            ids.Add(message.Id);
        }

        // 5 "pods" reservando lotes de 10 ao mesmo tempo.
        var claims = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            await using var db = sql.CreateContext();
            var batch = await new SqlOutboxStore(db).ClaimBatchAsync(10, TimeSpan.FromMinutes(1), now.AddMinutes(1));
            return batch.Select(m => m.Id).Where(ids.Contains).ToList();
        }));

        var claimed = claims.SelectMany(c => c).ToList();
        Assert.Equal(claimed.Count, claimed.Distinct().Count());
    }

    [Fact]
    public async Task ReservedMessageIsNotClaimedAgainUntilLockExpires()
    {
        var now = Base.AddYears(2);
        var (order, message) = NewOrderAndMessage(now);
        await using (var db = sql.CreateContext())
        {
            await new SqlOrderStore(db).GetOrAddAsync(order, message);
        }

        await using var store = sql.CreateContext();
        var outbox = new SqlOutboxStore(store);
        var first = await outbox.ClaimBatchAsync(1000, TimeSpan.FromSeconds(30), now);
        var during = await outbox.ClaimBatchAsync(1000, TimeSpan.FromSeconds(30), now.AddSeconds(10));
        var after = await outbox.ClaimBatchAsync(1000, TimeSpan.FromSeconds(30), now.AddSeconds(31));

        Assert.Contains(first, m => m.Id == message.Id);
        Assert.DoesNotContain(during, m => m.Id == message.Id);
        Assert.Contains(after, m => m.Id == message.Id);
    }

    [Fact]
    public async Task PublishedMessageIsNeverClaimedAgain()
    {
        var now = Base.AddYears(3);
        var (order, message) = NewOrderAndMessage(now);
        await using (var db = sql.CreateContext())
        {
            await new SqlOrderStore(db).GetOrAddAsync(order, message);
        }

        await using var store = sql.CreateContext();
        var outbox = new SqlOutboxStore(store);
        await outbox.ClaimBatchAsync(1000, TimeSpan.FromSeconds(30), now);
        await outbox.MarkPublishedAsync(message.Id, now);

        var later = await outbox.ClaimBatchAsync(1000, TimeSpan.FromSeconds(30), now.AddDays(1));

        Assert.DoesNotContain(later, m => m.Id == message.Id);
    }

    private static CreateOrderRequest Request() =>
        new(Guid.NewGuid(), [new CreateOrderItem("SKU-1", 1, 10m)], 10m, "BRL");

    private static (Order, OutboxMessage) NewOrderAndMessage(DateTimeOffset at)
    {
        var order = new Order(Guid.NewGuid(), $"test-{Guid.NewGuid():N}", Request(), at);
        return (order, PaymentRequested.ToOutbox(order, at));
    }
}
