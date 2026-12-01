using Analytics.Api.Features.Elt;
using Microsoft.Data.SqlClient;

namespace Analytics.Tests;

// Carga incremental contra SQL Server real, com os schemas reais de Sales e Payments.
[Collection(WarehouseTests.Name)]
public sealed class EltJobTests(WarehouseFixture db) : IAsyncLifetime
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);
    private readonly TestClock _clock = new(Noon);

    public Task InitializeAsync() => db.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task LoadsOrdersAndTheirLinesInBatches()
    {
        for (var i = 0; i < 5; i++)
        {
            await db.InsertOrderAsync(Guid.NewGuid(), "PendingPayment", Noon.AddMinutes(-i), ("CANECA", 2, 29.90m), ("BONE", 1, 39.90m));
        }

        // Lote de 2: precisa de 3 lotes para trazer os 5 pedidos.
        var result = await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        Assert.True(result.Ran);
        Assert.Equal(5, result.Orders);
        Assert.Equal(5, await Count("SELECT COUNT(*) FROM dw.FactOrder WHERE IsSynthetic = 0"));
        Assert.Equal(10, await Count("SELECT COUNT(*) FROM dw.FactOrderLine"));
        Assert.Equal(5 * 99.70m, await WarehouseFixture.ScalarAsync<decimal>(db.Analytics, "SELECT SUM(Total) FROM dw.FactOrder"));
        Assert.Equal(15, await Count("SELECT SUM(Units) FROM dw.FactOrder"));
    }

    [Fact]
    public async Task RunningAgainWithoutChangesReadsNothingAndChangesNothing()
    {
        await db.InsertOrderAsync(Guid.NewGuid(), "PendingPayment", Noon, ("CANECA", 1, 29.90m));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        var again = await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, again.Orders);
        Assert.Equal(1, await Count("SELECT COUNT(*) FROM dw.FactOrder"));
        Assert.Equal(1, await Count("SELECT COUNT(*) FROM dw.FactOrderLine"));
    }

    [Fact]
    public async Task PicksUpOnlyWhatChangedAndRecordsWhenTheOrderWasPaid()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await db.InsertOrderAsync(first, "PendingPayment", Noon, ("CANECA", 1, 29.90m));
        await db.InsertOrderAsync(second, "PendingPayment", Noon, ("BONE", 1, 39.90m));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        var paidAt = Noon.AddSeconds(4);
        await db.SetOrderStatusAsync(first, "Paid", paidAt);
        var result = await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, result.Orders);
        Assert.Equal("Paid", await WarehouseFixture.ScalarAsync<string>(db.Analytics, $"SELECT Status FROM dw.FactOrder WHERE OrderId = '{first}'"));
        Assert.Equal(paidAt, await WarehouseFixture.ScalarAsync<DateTimeOffset>(db.Analytics, $"SELECT PaidAt FROM dw.FactOrder WHERE OrderId = '{first}'"));
        Assert.Equal("PendingPayment", await WarehouseFixture.ScalarAsync<string>(db.Analytics, $"SELECT Status FROM dw.FactOrder WHERE OrderId = '{second}'"));
    }

    [Fact]
    public async Task APaymentThatWentThroughUnknownKeepsTheFlagAfterItIsResolved()
    {
        var order = Guid.NewGuid();
        var payment = Guid.NewGuid();
        await db.InsertOrderAsync(order, "PendingPayment", Noon, ("CANECA", 1, 29.90m));
        await db.InsertPaymentAsync(payment, order, "Unknown", 29.90m, Noon);
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        // A reconciliação resolveu: na origem, o Unknown sumiu.
        await db.SetPaymentStatusAsync(payment, "Paid", Noon.AddMinutes(10));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        Assert.Equal("Paid", await WarehouseFixture.ScalarAsync<string>(db.Analytics, $"SELECT Status FROM dw.FactPayment WHERE PaymentId = '{payment}'"));
        Assert.True(await WarehouseFixture.ScalarAsync<bool>(db.Analytics, $"SELECT WasUnknown FROM dw.FactPayment WHERE PaymentId = '{payment}'"));
        Assert.Equal(Noon.AddMinutes(10),
            await WarehouseFixture.ScalarAsync<DateTimeOffset>(db.Analytics, $"SELECT SettledAt FROM dw.FactPayment WHERE PaymentId = '{payment}'"));
    }

    [Fact]
    public async Task RecordsEachRunWithTheSourceRowCount()
    {
        await db.InsertOrderAsync(Guid.NewGuid(), "PendingPayment", Noon, ("CANECA", 1, 29.90m));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, await Count(
            $"SELECT SourceRowCount FROM etl.Run WHERE Source = '{EltJob.OrdersSource}' AND Status = 'Succeeded'"));
        Assert.Equal(1, await Count($"SELECT COUNT(*) FROM etl.Run WHERE Source = '{EltJob.PaymentsSource}'"));
    }

    [Fact]
    public async Task OnlyOneRunAtATime()
    {
        await db.InsertOrderAsync(Guid.NewGuid(), "PendingPayment", Noon, ("CANECA", 1, 29.90m));

        // Outra "réplica" segura a trava.
        await using var other = new SqlConnection(db.Analytics);
        await other.OpenAsync();
        await using (var hold = new SqlCommand(
            "EXEC sp_getapplock @Resource = 'analytics-elt', @LockMode = 'Exclusive', @LockOwner = 'Session';", other))
        {
            await hold.ExecuteNonQueryAsync();
        }

        var result = await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        Assert.False(result.Ran);
        Assert.Equal(0, await Count("SELECT COUNT(*) FROM dw.FactOrder"));
    }

    private Task<int> Count(string sql) => WarehouseFixture.ScalarAsync<int>(db.Analytics, sql);
}
