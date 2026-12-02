using Analytics.Api.Features.Dashboard;
using Totals = Analytics.Api.Features.Dashboard.SalesDriversMath.PeriodTotals;

namespace Analytics.Tests;

// Decomposição do TPV (AB#66): os três efeitos somam exatamente a variação.
public sealed class SalesDriversMathTests
{
    [Fact]
    public void EffectsAddUpToTheTpvChange()
    {
        // Antes: 100 pedidos, 80 pagos, ticket 50 (TPV 4000).
        // Agora: 120 pedidos, 90 pagos, ticket 55 (TPV 4950).
        var d = SalesDriversMath.Decompose(new Totals(120, 90, 4950m), new Totals(100, 80, 4000m));

        Assert.Equal(800m, d.VolumeEffect);          // +20 pedidos × 0,8 × 50
        Assert.Equal(-300m, d.ConversionEffect);     // 120 × (0,75 − 0,8) × 50
        Assert.Equal(450m, d.TicketEffect);          // 90 × (55 − 50)
        Assert.Equal(950m, d.VolumeEffect + d.ConversionEffect + d.TicketEffect);
        Assert.Equal(-5m, d.Conversion.DeltaPoints); // 75% − 80%
        Assert.Equal(20m, d.Orders.DeltaPercent);
        Assert.Equal(10m, d.AverageTicket.DeltaPercent);
    }

    [Fact]
    public void RoundingStillAddsUpToTheChange()
    {
        var d = SalesDriversMath.Decompose(new Totals(7, 5, 333.33m), new Totals(9, 4, 211.11m));

        Assert.Equal(122.22m, d.VolumeEffect!.Value + d.ConversionEffect!.Value + d.TicketEffect!.Value);
    }

    [Fact]
    public void WithoutPaidOrdersBeforeThereIsNoBaseToSplit()
    {
        var d = SalesDriversMath.Decompose(new Totals(10, 8, 400m), new Totals(0, 0, 0m));

        Assert.Null(d.VolumeEffect);
        Assert.Null(d.ConversionEffect);
        Assert.Null(d.TicketEffect);
        Assert.Null(d.Orders.DeltaPercent);
    }

    [Theory]
    [InlineData(10.0, "up")]
    [InlineData(-0.01, "down")]
    [InlineData(0.0, "flat")]
    public void DirectionFollowsTheSign(double delta, string expected) =>
        Assert.Equal(expected, SalesDriversMath.Direction((decimal)delta));
}

// A consulta sobre dados conhecidos que passaram pela carga real (SQL Server de verdade).
[Collection(WarehouseTests.Name)]
public sealed class SalesDriversQueryTests(WarehouseFixture db) : IAsyncLifetime
{
    // 15h UTC = meio-dia em Brasília.
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);
    private readonly TestClock _clock = new(Now);

    public Task InitializeAsync() => db.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task ExplainsTheChangeByVolumeConversionTicketProductsAndCustomers()
    {
        var loyal = Guid.NewGuid();
        // Período anterior (ontem, com days = 1): 2 pedidos, 1 pago (caneca 100), 1 recusado.
        var yesterday = Now.AddDays(-1);
        await PaidAsync(loyal, yesterday, ("CANECA", 1, 100m));
        await db.InsertOrderAsync(Guid.NewGuid(), "PaymentFailed", yesterday, ("BONE", 1, 40m));
        // Período atual (hoje): 3 pedidos pagos. O cliente fiel volta (boné 60);
        // dois clientes novos (caneca 100 e boné 60 + adesivos 20).
        await PaidAsync(loyal, Now.AddHours(-2), ("BONE", 1, 60m));
        await PaidAsync(Guid.NewGuid(), Now.AddHours(-2), ("CANECA", 1, 100m));
        await PaidAsync(Guid.NewGuid(), Now.AddHours(-1), ("BONE", 1, 60m), ("ADESIVOS", 1, 20m));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        var drivers = await new SalesDriversQuery(db.Configuration, _clock).GetAsync(1, true, CancellationToken.None);

        Assert.Equal("up", drivers.Direction);
        Assert.Equal(new Change(240m, 100m, 140m, 140m), drivers.Tpv);
        var d = drivers.Decomposition;
        Assert.Equal(140m, d.VolumeEffect + d.ConversionEffect + d.TicketEffect);
        Assert.Equal(50m, d.VolumeEffect);      // +1 pedido × 50% × 100
        Assert.Equal(50m, d.Conversion.DeltaPoints); // 100% − 50%
        // Quem mais mudou primeiro: boné +120, adesivos +20, caneca 0.
        Assert.Equal(["BONE", "ADESIVOS", "CANECA"], drivers.Products.Select(p => p.Sku));
        Assert.Equal(120m, drivers.Products[0].Revenue.Delta);
        Assert.Equal(85.7m, drivers.Products[0].ShareOfTpvChangePercent);
        Assert.Equal(2, drivers.Customers.New.CustomersCurrent);
        Assert.Equal(1, drivers.Customers.Returning.CustomersCurrent);
        Assert.Equal(60m, drivers.Customers.Returning.Tpv.Current);
        Assert.Empty(drivers.Notes);
    }

    [Fact]
    public async Task SaysWhenThereIsNoPreviousPeriodToCompare()
    {
        await PaidAsync(Guid.NewGuid(), Now.AddHours(-1), ("CANECA", 1, 30m));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        var drivers = await new SalesDriversQuery(db.Configuration, _clock).GetAsync(1, true, CancellationToken.None);

        Assert.Null(drivers.Tpv.DeltaPercent);
        Assert.Null(drivers.Decomposition.VolumeEffect);
        Assert.Contains("previous-period-has-no-paid-orders", drivers.Notes);
    }

    private async Task PaidAsync(Guid customer, DateTimeOffset at, params (string Sku, int Quantity, decimal Price)[] items)
    {
        var order = Guid.NewGuid();
        await db.InsertOrderAsync(order, customer, "Paid", at, items);
        await db.InsertPaymentAsync(Guid.NewGuid(), order, "Paid", items.Sum(i => i.Quantity * i.Price), at);
    }
}
