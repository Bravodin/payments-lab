using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Analytics.Api.Features.Dashboard;
using Analytics.Api.Features.Elt;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;

namespace Analytics.Tests;

// As métricas do dashboard, calculadas sobre dados conhecidos que passaram pela carga real.
[Collection(WarehouseTests.Name)]
public sealed class DashboardQueryTests(WarehouseFixture db) : IAsyncLifetime
{
    // 15h UTC = meio-dia em Brasília.
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);
    private readonly TestClock _clock = new(Now);

    public Task InitializeAsync() => db.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task ComputesTheExecutiveKpisFromWhatWasLoaded()
    {
        // Hoje: 4 pedidos. 2 pagos (100 + 50), 1 recusado, 1 cancelado.
        var at = Now.AddHours(-2);
        await PaidAsync(at, 100m, payIn: TimeSpan.FromSeconds(2));
        await PaidAsync(at, 50m, payIn: TimeSpan.FromSeconds(4));
        await FailedAsync(at, 30m);
        await db.InsertOrderAsync(Guid.NewGuid(), "Cancelled", at, ("BONE", 1, 39.90m));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        var dashboard = await Query().GetAsync(days: 1, includeSynthetic: true, CancellationToken.None);

        Assert.Equal(150m, dashboard.Kpis.Tpv.Current);
        Assert.Equal(4, dashboard.Kpis.Orders.Current);
        Assert.Equal(2, dashboard.Kpis.PaidOrders.Current);
        Assert.Equal(0.5m, dashboard.Kpis.Conversion.Current);     // 2 pagos de 4 criados
        Assert.Equal(0.6667m, dashboard.Kpis.Approval.Current);    // 2 aprovados de 3 decididos
        Assert.Equal(75m, dashboard.Kpis.AverageTicket.Current);
        Assert.Equal(0.25m, dashboard.Kpis.CancelRate.Current);
        Assert.Equal(3m, dashboard.Kpis.TimeToPayP50Seconds.Current);
        Assert.Equal(new Funnel(4, 3, 2), dashboard.Funnel);
        Assert.Equal("CANECA", dashboard.TopProducts[0].Sku);
        Assert.Equal(150m, dashboard.Daily.Single().Tpv);
    }

    [Fact]
    public async Task SyntheticHistoryCanBeLeftOut()
    {
        await PaidAsync(Now.AddHours(-1), 100m, payIn: TimeSpan.FromSeconds(2));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);
        var options = Options.Create(new EltOptions { SyntheticHistoryDays = 30 });
        await new SyntheticHistory(db.Configuration, options, _clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<SyntheticHistory>.Instance)
            .EnsureAsync(CancellationToken.None);

        var withHistory = await Query().GetAsync(30, includeSynthetic: true, CancellationToken.None);
        var realOnly = await Query().GetAsync(30, includeSynthetic: false, CancellationToken.None);

        Assert.True(withHistory.Kpis.Orders.Current > 1000);
        Assert.Equal(1, realOnly.Kpis.Orders.Current);
        Assert.Equal(100m, realOnly.Kpis.Tpv.Current);
        Assert.True(realOnly.Quality.SyntheticOrders > 1000);
    }

    [Fact]
    public async Task GeneratingTheHistoryTwiceDoesNotDuplicateIt()
    {
        var options = Options.Create(new EltOptions { SyntheticHistoryDays = 10 });
        var history = new SyntheticHistory(db.Configuration, options, _clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SyntheticHistory>.Instance);

        var first = await history.EnsureAsync(CancellationToken.None);
        var second = await history.EnsureAsync(CancellationToken.None);

        Assert.True(first > 0);
        Assert.Equal(0, second);
        Assert.Equal(first, await WarehouseFixture.ScalarAsync<int>(db.Analytics, "SELECT COUNT(*) FROM dw.FactOrder WHERE IsSynthetic = 1"));
    }

    [Fact]
    public async Task QualityChecksCatchAPaidOrderWithoutAPaidPayment()
    {
        // Pedido pago há 10 minutos, mas o pagamento dele ficou Failed: inconsistência.
        var order = Guid.NewGuid();
        var at = Now.AddMinutes(-10);
        await db.InsertOrderAsync(order, "Paid", at, ("CANECA", 1, 29.90m));
        await db.InsertPaymentAsync(Guid.NewGuid(), order, "Failed", 29.90m, at);
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        var dashboard = await Query().GetAsync(1, true, CancellationToken.None);
        var check = dashboard.Quality.Checks.Single(c => c.Id == "paid-orders-have-paid-payment");

        Assert.False(check.Ok);
        Assert.Equal(1, check.Value);
        Assert.True(dashboard.Quality.Checks.Single(c => c.Id == "completeness").Ok);
        Assert.True(dashboard.Quality.Checks.Single(c => c.Id == "freshness").Ok);
    }

    [Fact]
    public async Task ConsistentDataPassesEveryCheck()
    {
        await PaidAsync(Now.AddMinutes(-30), 100m, payIn: TimeSpan.FromSeconds(3));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        var dashboard = await Query().GetAsync(1, true, CancellationToken.None);

        Assert.All(dashboard.Quality.Checks, check => Assert.True(check.Ok, check.Id));
    }

    [Fact]
    public async Task TheEndpointReturnsTheDashboardAsJson()
    {
        await PaidAsync(Now.AddMinutes(-30), 100m, payIn: TimeSpan.FromSeconds(3));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        await using var factory = new WebApplicationFactory<DashboardQuery>().WithWebHostBuilder(host =>
        {
            host.UseSetting("ConnectionStrings:Analytics", db.Analytics);
            host.UseSetting("Elt:Enabled", "false");
        });
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/analytics/dashboard?days=7&synthetic=false", UriKind.Relative));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(7, body.GetProperty("daily").GetArrayLength());
        Assert.False(body.GetProperty("includeSynthetic").GetBoolean());
        Assert.True(body.GetProperty("kpis").TryGetProperty("tpv", out _));
    }

    [Fact]
    public async Task TheExcelExportHasTheSameNumbersAsTheJson()
    {
        await PaidAsync(Now.AddMinutes(-30), 100m, payIn: TimeSpan.FromSeconds(3));
        await PaidAsync(Now.AddMinutes(-20), 50m, payIn: TimeSpan.FromSeconds(5));
        await db.Job(_clock).RunOnceAsync(CancellationToken.None);

        await using var factory = new WebApplicationFactory<DashboardQuery>().WithWebHostBuilder(host =>
        {
            host.UseSetting("ConnectionStrings:Analytics", db.Analytics);
            host.UseSetting("Elt:Enabled", "false");
        });
        using var client = factory.CreateClient();

        var json = await client.GetFromJsonAsync<JsonElement>(new Uri("/analytics/dashboard?days=7&synthetic=false", UriKind.Relative));
        using var response = await client.GetAsync(new Uri("/analytics/dashboard.xlsx?days=7&synthetic=false", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(DashboardWorkbook.ContentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Matches(@"^dashboard-\d{4}-\d{2}-\d{2}-7d\.xlsx$", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        using var workbook = new ClosedXML.Excel.XLWorkbook(await response.Content.ReadAsStreamAsync());
        var summary = workbook.Worksheet("Resumo");
        decimal Current(string label) => summary.RowsUsed().Single(r => r.Cell(1).GetString() == label).Cell(2).GetValue<decimal>();

        var kpis = json.GetProperty("kpis");
        Assert.Equal(kpis.GetProperty("tpv").GetProperty("current").GetDecimal(), Current("TPV (volume pago)"));
        Assert.Equal(kpis.GetProperty("paidOrders").GetProperty("current").GetDecimal(), Current("Pedidos pagos"));
        Assert.Equal(kpis.GetProperty("conversion").GetProperty("current").GetDecimal(), Current("Conversão"));
        Assert.Equal(150m, Current("TPV (volume pago)"));

        // Aba Dados (AB#67): uma linha por item do período; a receita paga soma o TPV da tela.
        var data = workbook.Worksheet("Dados").Tables.Single();
        var paidRevenue = data.DataRange.Rows().Sum(r => r.Field("Receita paga").GetValue<decimal>());
        Assert.Equal(kpis.GetProperty("tpv").GetProperty("current").GetDecimal(), paidRevenue);
        Assert.Equal(2, workbook.Worksheets.Count(s => s.PivotTables.Any()));
    }

    private DashboardQuery Query() =>
        new(db.Configuration, Options.Create(new EltOptions { IntervalSeconds = 60 }), _clock);

    private async Task PaidAsync(DateTimeOffset at, decimal amount, TimeSpan payIn)
    {
        var order = Guid.NewGuid();
        await db.InsertOrderAsync(order, "Paid", at, ("CANECA", 1, amount));
        // UpdatedAt do pedido = quando ficou pago; CreatedAt continua o da criação.
        await db.SetOrderStatusAsync(order, "Paid", at + payIn);
        await db.InsertPaymentAsync(Guid.NewGuid(), order, "Paid", amount, at);
    }

    private async Task FailedAsync(DateTimeOffset at, decimal amount)
    {
        var order = Guid.NewGuid();
        await db.InsertOrderAsync(order, "PaymentFailed", at, ("ADESIVOS", 1, amount));
        await db.InsertPaymentAsync(Guid.NewGuid(), order, "Failed", amount, at);
    }
}
