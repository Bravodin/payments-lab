using Analytics.Api.Features.Dashboard;
using ClosedXML.Excel;

namespace Analytics.Tests;

// A planilha é montada do mesmo DashboardResponse do JSON: os números têm que ser os mesmos.
public sealed class DashboardWorkbookTests
{
    // 15h UTC = meio-dia em Brasília.
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void HasOneSheetPerPartOfTheDashboard()
    {
        using var workbook = Open(Sample(), english: false);

        Assert.Equal(
            ["Resumo", "Vendas por dia", "Funil", "Produtos", "Dia da semana", "Qualidade dos dados"],
            workbook.Worksheets.Select(s => s.Name));
    }

    [Fact]
    public void TheSummaryHasTheSameNumbersAsTheDashboard()
    {
        var dashboard = Sample();
        using var workbook = Open(dashboard, english: false);
        var summary = workbook.Worksheet("Resumo");

        var tpv = Kpi(summary, "TPV (volume pago)");
        Assert.Equal(dashboard.Kpis.Tpv.Current, tpv.Cell(2).GetValue<decimal>());
        Assert.Equal(dashboard.Kpis.Tpv.Previous, tpv.Cell(3).GetValue<decimal>());
        // Valores variam em %: (1.500 − 1.000) ÷ 1.000 = 50%.
        Assert.Equal(0.5m, tpv.Cell(4).GetValue<decimal>());
        Assert.Equal("0.0%", tpv.Cell(4).Style.NumberFormat.Format);

        var orders = Kpi(summary, "Pedidos pagos");
        Assert.Equal(dashboard.Kpis.PaidOrders.Current, orders.Cell(2).GetValue<decimal>());

        // Taxas variam em pontos percentuais: 0,92 − 0,90 = +2,0 p.p.
        var conversion = Kpi(summary, "Conversão");
        Assert.Equal(dashboard.Kpis.Conversion.Current, conversion.Cell(2).GetValue<decimal>());
        Assert.Equal(2m, conversion.Cell(4).GetValue<decimal>());
        Assert.Contains("p.p.", conversion.Cell(4).Style.NumberFormat.Format, StringComparison.Ordinal);

        // Sem período anterior, não há variação (nada de dividir por zero).
        Assert.Equal("—", Kpi(summary, "Unknown vistos").Cell(4).GetString());
    }

    [Fact]
    public void TheOtherSheetsCarryTheDashboardRows()
    {
        var dashboard = Sample();
        using var workbook = Open(dashboard, english: false);

        var daily = workbook.Worksheet("Vendas por dia");
        Assert.Equal(dashboard.Daily.Count + 1, daily.LastRowUsed()!.RowNumber());
        Assert.Equal(dashboard.Daily[^1].Tpv, daily.Cell(dashboard.Daily.Count + 1, 4).GetValue<decimal>());

        var funnel = workbook.Worksheet("Funil");
        Assert.Equal(dashboard.Funnel.Paid, funnel.Cell(4, 2).GetValue<long>());

        var products = workbook.Worksheet("Produtos");
        Assert.Equal("Caneca", products.Cell(2, 1).GetString());
        Assert.Equal(dashboard.TopProducts[0].Revenue, products.Cell(2, 4).GetValue<decimal>());

        var weekdays = workbook.Worksheet("Dia da semana");
        Assert.Equal("Domingo", weekdays.Cell(2, 1).GetString());

        var quality = workbook.Worksheet("Qualidade dos dados");
        Assert.Equal("Nenhum pagamento sem pedido", quality.Cell(3, 1).GetString());
        Assert.Equal("Não", quality.Cell(3, 3).GetString());
        Assert.Equal(7, quality.Cell(3, 4).GetValue<long>());
    }

    [Fact]
    public void HeadersAreBoldAndFrozen()
    {
        using var workbook = Open(Sample(), english: false);
        var funnel = workbook.Worksheet("Funil");

        Assert.True(funnel.Cell(1, 1).Style.Font.Bold);
        Assert.Equal(1, funnel.SheetView.SplitRow);
        Assert.Equal("[$R$-416] #,##0.00", workbook.Worksheet("Produtos").Cell(2, 4).Style.NumberFormat.Format);
    }

    [Fact]
    public void SpeaksEnglishWhenAsked()
    {
        using var workbook = Open(Sample(), english: true);

        Assert.Equal("Summary", workbook.Worksheets.First().Name);
        Assert.NotNull(Kpi(workbook.Worksheet("Summary"), "TPV (paid volume)"));
        Assert.Equal("Mug", workbook.Worksheet("Products").Cell(2, 1).GetString());
    }

    [Fact]
    public void TheFileNameHasTheBusinessDayAndThePeriod()
    {
        Assert.Equal("dashboard-2026-12-01-30d.xlsx", DashboardWorkbook.FileName(Sample()));
    }

    private static XLWorkbook Open(DashboardResponse dashboard, bool english) =>
        new(new MemoryStream(DashboardWorkbook.Build(dashboard, english)));

    private static IXLRow Kpi(IXLWorksheet sheet, string label) =>
        sheet.RowsUsed().Single(r => r.Cell(1).GetString() == label);

    private static DashboardResponse Sample()
    {
        var from = new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.FromHours(-3));
        var daily = Enumerable.Range(0, 30)
            .Select(i => new DailyPoint(new DateOnly(2026, 11, 2).AddDays(i), 10 + i, 9 + i, 100m + i, 0.9m))
            .ToList();
        return new DashboardResponse(
            new DashboardPeriod(from, Now, from.AddDays(-30), 30),
            IncludeSynthetic: true,
            new DashboardKpis(
                Tpv: new Metric(1500m, 1000m),
                Orders: new Metric(120m, 100m),
                PaidOrders: new Metric(110m, 90m),
                Conversion: new Metric(0.92m, 0.90m),
                Approval: new Metric(0.95m, 0.95m),
                AverageTicket: new Metric(13.64m, 11.11m),
                Customers: new Metric(80m, 70m),
                CancelRate: new Metric(0.02m, 0.03m),
                TimeToPayP50Seconds: new Metric(4.2m, 5m),
                TimeToPayP95Seconds: new Metric(9.8m, 12m),
                UnknownSeen: new Metric(3m, null),
                UnknownResolved: new Metric(3m, null)),
            daily,
            [new StatusCount("Paid", 110)],
            new Funnel(120, 115, 110),
            [new ProductSales("CANECA", 40, 1600m), new ProductSales("BONE", 10, 450m)],
            [new WeekdayAverage(1, 12.5m, 650.75m), new WeekdayAverage(2, 14m, 700m)],
            new DataQuality(
                [new SourceFreshness("sales.orders", Now.AddSeconds(-3), 3, 0, 123, 123)],
                FailedRuns24h: 0,
                SyntheticOrders: 11589,
                [new QualityCheck("freshness", true, 3), new QualityCheck("payments-have-order", false, 7)]));
    }
}
