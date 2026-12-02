using Analytics.Api.Features.Elt;
using ClosedXML.Excel;

namespace Analytics.Api.Features.Dashboard;

// Exportação do dashboard para Excel (AB#64). Recebe o mesmo DashboardResponse do JSON, então
// a planilha nunca tem um número que a tela não tenha: nada de consulta ou cálculo próprio além
// das variações (atual × anterior), feitas do mesmo jeito que a tela.
// Com as linhas de venda (AB#67), ganha a aba "Dados" (um item de pedido por linha, como tabela do
// Excel) e tabelas dinâmicas prontas sobre ela, que o Excel recalcula ao abrir.
public static class DashboardWorkbook
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private const string Money = "[$R$-416] #,##0.00";
    private const string Integer = "#,##0";
    private const string Percent = "0.0%";
    private const string Points = "+0.0\" p.p.\";-0.0\" p.p.\";0.0\" p.p.\"";
    private const string Seconds = "#,##0.0\" s\"";
    private const string DateTimeFormat = "dd/mm/yyyy hh:mm";
    private const string DateFormat = "dd/mm/yyyy";

    private enum Kind { Value, Rate }

    private sealed record Row(string Pt, string En, Func<DashboardKpis, Metric> Metric, string Format, Kind Kind);

    // Mesmos indicadores e mesmos nomes da tela (storefront/dashboard.js, docs/analytics/metricas.md).
    private static readonly Row[] Kpis =
    [
        new("TPV (volume pago)", "TPV (paid volume)", k => k.Tpv, Money, Kind.Value),
        new("Pedidos criados", "Orders created", k => k.Orders, Integer, Kind.Value),
        new("Pedidos pagos", "Paid orders", k => k.PaidOrders, Integer, Kind.Value),
        new("Ticket médio", "Average ticket", k => k.AverageTicket, Money, Kind.Value),
        new("Conversão", "Conversion", k => k.Conversion, Percent, Kind.Rate),
        new("Aprovação", "Approval rate", k => k.Approval, Percent, Kind.Rate),
        new("Clientes únicos", "Unique customers", k => k.Customers, Integer, Kind.Value),
        new("Cancelamento", "Cancellation rate", k => k.CancelRate, Percent, Kind.Rate),
        new("Tempo até pagar (mediana)", "Time to pay (median)", k => k.TimeToPayP50Seconds, Seconds, Kind.Value),
        new("Tempo até pagar (p95)", "Time to pay (p95)", k => k.TimeToPayP95Seconds, Seconds, Kind.Value),
        new("Unknown vistos", "Unknown seen", k => k.UnknownSeen, Integer, Kind.Value),
        new("Unknown resolvidos", "Unknown resolved", k => k.UnknownResolved, Integer, Kind.Value),
    ];

    private static readonly Dictionary<string, (string Pt, string En)> Products = new()
    {
        ["CAMISETA-P"] = ("Camiseta", "T-shirt"),
        ["BONE"] = ("Boné", "Cap"),
        ["CANECA"] = ("Caneca", "Mug"),
        ["ADESIVOS"] = ("Adesivos", "Stickers"),
    };

    private static readonly Dictionary<string, (string Pt, string En)> Checks = new()
    {
        ["freshness"] = ("Dados recentes (carga nos últimos 3 ciclos)", "Fresh data (loaded within 3 cycles)"),
        ["completeness"] = ("Tudo da origem chegou ao warehouse", "Everything from the source reached the warehouse"),
        ["paid-orders-have-paid-payment"] = ("Todo pedido pago tem pagamento aprovado", "Every paid order has an approved payment"),
        ["paid-payments-have-paid-order"] = ("Todo pagamento aprovado tem pedido pago", "Every approved payment has a paid order"),
        ["payments-have-order"] = ("Nenhum pagamento sem pedido", "No payment without an order"),
        ["no-stuck-unknown"] = ("Nenhum Unknown parado há mais de 1 h", "No Unknown stuck for more than 1 h"),
        ["pipeline-runs"] = ("Nenhuma carga com falha em 24 h", "No failed load in 24 h"),
    };

    private static readonly string[] WeekdaysPt = ["Domingo", "Segunda", "Terça", "Quarta", "Quinta", "Sexta", "Sábado"];
    private static readonly string[] WeekdaysEn = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    /// <summary>Nome do arquivo: dashboard-&lt;dia de negócio&gt;-&lt;N&gt;d.xlsx.</summary>
    public static string FileName(DashboardResponse dashboard)
    {
        ArgumentNullException.ThrowIfNull(dashboard);
        return $"dashboard-{BusinessCalendar.DayOf(dashboard.Period.To):yyyy-MM-dd}-{dashboard.Period.Days}d.xlsx";
    }

    private static readonly Dictionary<string, (string Pt, string En)> Statuses = new()
    {
        ["Paid"] = ("Pago", "Paid"),
        ["PaymentFailed"] = ("Pagamento recusado", "Payment declined"),
        ["Cancelled"] = ("Cancelado", "Cancelled"),
        ["PendingPayment"] = ("Aguardando pagamento", "Awaiting payment"),
    };

    public static byte[] Build(DashboardResponse dashboard, bool english, IReadOnlyList<SalesLine>? lines = null)
    {
        ArgumentNullException.ThrowIfNull(dashboard);
        string T(string pt, string en) => english ? en : pt;

        using var workbook = new XLWorkbook();
        Summary(workbook.AddWorksheet(T("Resumo", "Summary")), dashboard, english);
        Daily(workbook.AddWorksheet(T("Vendas por dia", "Daily sales")), dashboard, english);
        Funnel(workbook.AddWorksheet(T("Funil", "Funnel")), dashboard, english);
        TopProducts(workbook.AddWorksheet(T("Produtos", "Products")), dashboard, english);
        Weekdays(workbook.AddWorksheet(T("Dia da semana", "Weekday")), dashboard, english);
        Quality(workbook.AddWorksheet(T("Qualidade dos dados", "Data quality")), dashboard, english);
        if (lines != null)
        {
            var data = Data(workbook.AddWorksheet(T("Dados", "Data")), lines, english);
            Pivots(workbook, data, english);
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void Summary(IXLWorksheet sheet, DashboardResponse d, bool en)
    {
        string T(string pt, string english) => en ? english : pt;
        var period = d.Period;

        sheet.Cell(1, 1).Value = T("Dashboard executivo · Payments Lab", "Executive dashboard · Payments Lab");
        sheet.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);

        var info = new (string Label, XLCellValue Value, string? Format)[]
        {
            (T("Período", "Period"), T($"Últimos {period.Days} dias", $"Last {period.Days} days"), null),
            (T("De", "From"), Local(period.From), DateTimeFormat),
            (T("Até (gerado em)", "To (generated at)"), Local(period.To), DateTimeFormat),
            (T("Período anterior desde", "Previous period from"), Local(period.PreviousFrom), DateTimeFormat),
            (T("Inclui histórico sintético", "Includes synthetic history"), d.IncludeSynthetic ? T("Sim", "Yes") : T("Não", "No"), null),
            (T("Fuso", "Time zone"), T("Brasília (UTC−3)", "Brasília (UTC−3)"), null),
        };
        var row = 3;
        foreach (var (label, value, format) in info)
        {
            sheet.Cell(row, 1).Value = label;
            sheet.Cell(row, 2).Value = value;
            if (format != null)
            {
                sheet.Cell(row, 2).Style.NumberFormat.Format = format;
            }
            row++;
        }

        row++;
        var header = row;
        Header(sheet, header, T("Indicador", "Indicator"), T("Atual", "Current"), T("Anterior", "Previous"), T("Variação", "Change"));
        foreach (var kpi in Kpis)
        {
            row++;
            var metric = kpi.Metric(d.Kpis);
            sheet.Cell(row, 1).Value = T(kpi.Pt, kpi.En);
            Number(sheet.Cell(row, 2), metric.Current, kpi.Format);
            Number(sheet.Cell(row, 3), metric.Previous, kpi.Format);
            if (kpi.Kind == Kind.Rate)
            {
                // Taxas variam em pontos percentuais (0,90 → 0,92 = +2,0 p.p.).
                Number(sheet.Cell(row, 4), metric is { Current: { } c, Previous: { } p } ? (c - p) * 100 : null, Points);
            }
            else
            {
                Number(sheet.Cell(row, 4), metric is { Current: { } c, Previous: { } p } && p != 0 ? (c - p) / p : null, Percent);
            }
        }

        row += 2;
        sheet.Cell(row, 1).Value = T(
            "Definições: docs/analytics/metricas.md. Valores: atual = período; anterior = mesmo número de dias logo antes; variação em % para valores e p.p. para taxas.",
            "Definitions: docs/analytics/metricas.md. Current = period; previous = the same number of days right before; change in % for values and p.p. for rates.");
        sheet.Cell(row, 1).Style.Font.SetItalic();

        Finish(sheet, header, skipRows: [1, row]);
    }

    private static void Daily(IXLWorksheet sheet, DashboardResponse d, bool en)
    {
        string T(string pt, string english) => en ? english : pt;
        Header(sheet, 1, T("Dia", "Day"), T("Pedidos", "Orders"), T("Pedidos pagos", "Paid orders"), "TPV", T("Aprovação", "Approval rate"));
        var row = 1;
        foreach (var point in d.Daily)
        {
            row++;
            sheet.Cell(row, 1).Value = point.Date.ToDateTime(TimeOnly.MinValue);
            sheet.Cell(row, 1).Style.NumberFormat.Format = DateFormat;
            Number(sheet.Cell(row, 2), point.Orders, Integer);
            Number(sheet.Cell(row, 3), point.PaidOrders, Integer);
            Number(sheet.Cell(row, 4), point.Tpv, Money);
            Number(sheet.Cell(row, 5), point.Approval, Percent);
        }
        Finish(sheet, 1);
    }

    private static void Funnel(IXLWorksheet sheet, DashboardResponse d, bool en)
    {
        string T(string pt, string english) => en ? english : pt;
        Header(sheet, 1, T("Etapa", "Stage"), T("Pedidos", "Orders"), T("% dos criados", "% of created"));
        var steps = new (string Label, long Value)[]
        {
            (T("Criados", "Created"), d.Funnel.Created),
            (T("Com pagamento pedido", "Payment requested"), d.Funnel.PaymentRequested),
            (T("Pagos", "Paid"), d.Funnel.Paid),
        };
        var row = 1;
        foreach (var (label, value) in steps)
        {
            row++;
            sheet.Cell(row, 1).Value = label;
            Number(sheet.Cell(row, 2), value, Integer);
            Number(sheet.Cell(row, 3), d.Funnel.Created == 0 ? null : (decimal)value / d.Funnel.Created, Percent);
        }
        Finish(sheet, 1);
    }

    private static void TopProducts(IXLWorksheet sheet, DashboardResponse d, bool en)
    {
        string T(string pt, string english) => en ? english : pt;
        Header(sheet, 1, T("Produto", "Product"), "SKU", T("Unidades", "Units"), T("Receita", "Revenue"));
        var row = 1;
        foreach (var product in d.TopProducts)
        {
            row++;
            sheet.Cell(row, 1).Value = Products.TryGetValue(product.Sku, out var name) ? (en ? name.En : name.Pt) : product.Sku;
            sheet.Cell(row, 2).Value = product.Sku;
            Number(sheet.Cell(row, 3), product.Units, Integer);
            Number(sheet.Cell(row, 4), product.Revenue, Money);
        }
        Finish(sheet, 1);
    }

    private static void Weekdays(IXLWorksheet sheet, DashboardResponse d, bool en)
    {
        string T(string pt, string english) => en ? english : pt;
        Header(sheet, 1, T("Dia da semana", "Weekday"), T("Pedidos por dia (média)", "Orders per day (avg)"), T("TPV por dia (média)", "TPV per day (avg)"));
        var names = en ? WeekdaysEn : WeekdaysPt;
        var row = 1;
        // DayOfWeek do warehouse: 1 = domingo … 7 = sábado (dw.DimDate).
        foreach (var weekday in d.Weekdays.OrderBy(w => w.DayOfWeek))
        {
            row++;
            sheet.Cell(row, 1).Value = weekday.DayOfWeek is >= 1 and <= 7 ? names[weekday.DayOfWeek - 1] : weekday.DayOfWeek.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Number(sheet.Cell(row, 2), weekday.AverageOrders, "#,##0.0");
            Number(sheet.Cell(row, 3), weekday.AverageTpv, Money);
        }
        Finish(sheet, 1);
    }

    private static void Quality(IXLWorksheet sheet, DashboardResponse d, bool en)
    {
        string T(string pt, string english) => en ? english : pt;
        Header(sheet, 1, T("Checagem", "Check"), "Id", "OK", T("Valor", "Value"));
        var row = 1;
        foreach (var check in d.Quality.Checks)
        {
            row++;
            sheet.Cell(row, 1).Value = Checks.TryGetValue(check.Id, out var name) ? (en ? name.En : name.Pt) : check.Id;
            sheet.Cell(row, 2).Value = check.Id;
            sheet.Cell(row, 3).Value = check.Ok ? T("Sim", "Yes") : T("Não", "No");
            sheet.Cell(row, 3).Style.Font.SetFontColor(check.Ok ? XLColor.FromHtml("#1a8f55") : XLColor.FromHtml("#c53030"));
            Number(sheet.Cell(row, 4), check.Value, Integer);
        }

        row += 2;
        var sources = row;
        Header(sheet, sources, T("Fonte", "Source"), T("Última carga", "Last load"), T("Atraso (s)", "Lag (s)"), T("Linhas na origem", "Source rows"), T("Linhas no warehouse", "Warehouse rows"));
        foreach (var source in d.Quality.Sources)
        {
            row++;
            sheet.Cell(row, 1).Value = source.Source;
            if (source.LastSuccessAt is { } at)
            {
                sheet.Cell(row, 2).Value = Local(at);
                sheet.Cell(row, 2).Style.NumberFormat.Format = DateTimeFormat;
            }
            Number(sheet.Cell(row, 3), source.LagSeconds, Integer);
            Number(sheet.Cell(row, 4), source.SourceRowCount, Integer);
            Number(sheet.Cell(row, 5), source.WarehouseRowCount, Integer);
        }

        row += 2;
        sheet.Cell(row, 1).Value = T(
            $"Cargas com falha em 24 h: {d.Quality.FailedRuns24h}. Pedidos do histórico sintético no warehouse: {d.Quality.SyntheticOrders:N0}. As checagens usam só dados reais.",
            $"Failed loads in 24 h: {d.Quality.FailedRuns24h}. Synthetic history orders in the warehouse: {d.Quality.SyntheticOrders:N0}. Checks use real data only.");
        sheet.Cell(row, 1).Style.Font.SetItalic();

        Finish(sheet, 1, skipRows: [row]);
    }

    // ---------- dados e tabelas dinâmicas (AB#67) ----------

    // Nomes das colunas da aba Dados; as tabelas dinâmicas se referem a elas pelo nome.
    private sealed record Columns(
        string Day, string Week, string Weekday, string Product, string Sku, string Status,
        string Quantity, string UnitPrice, string Value, string PaidRevenue, string Origin)
    {
        public static Columns For(bool en) => en
            ? new("Date", "Week (Monday)", "Weekday", "Product", "SKU", "Status", "Quantity", "Unit price", "Value", "Paid revenue", "Origin")
            : new("Data", "Semana (segunda)", "Dia da semana", "Produto", "SKU", "Status", "Quantidade", "Preço unitário", "Valor", "Receita paga", "Origem");
    }

    private static IXLTable Data(IXLWorksheet sheet, IReadOnlyList<SalesLine> lines, bool en)
    {
        string T(string pt, string english) => en ? english : pt;
        var c = Columns.For(en);
        var names = en ? WeekdaysEn : WeekdaysPt;
        Header(sheet, 1, c.Day, c.Week, c.Weekday, c.Product, c.Sku, c.Status, c.Quantity, c.UnitPrice, c.Value, c.PaidRevenue, c.Origin);

        var row = 1;
        foreach (var line in lines)
        {
            row++;
            var weekday = line.DayOfWeek is >= 1 and <= 7 ? line.DayOfWeek : 1;
            // Semana começando na segunda: domingo (1) volta 6 dias, segunda (2) fica, terça (3) volta 1...
            var monday = line.Day.AddDays(-((weekday + 5) % 7));
            sheet.Cell(row, 1).Value = line.Day.ToDateTime(TimeOnly.MinValue);
            sheet.Cell(row, 2).Value = monday.ToDateTime(TimeOnly.MinValue);
            // "1 · Domingo": o número mantém a ordem da semana na tabela dinâmica.
            sheet.Cell(row, 3).Value = $"{weekday} · {names[weekday - 1]}";
            sheet.Cell(row, 4).Value = Products.TryGetValue(line.Sku, out var product) ? (en ? product.En : product.Pt) : line.Sku;
            sheet.Cell(row, 5).Value = line.Sku;
            sheet.Cell(row, 6).Value = Statuses.TryGetValue(line.Status, out var status) ? (en ? status.En : status.Pt) : line.Status;
            sheet.Cell(row, 7).Value = line.Quantity;
            sheet.Cell(row, 8).Value = line.UnitPrice;
            sheet.Cell(row, 9).Value = line.LineTotal;
            // Receita paga = valor do item só quando o pedido foi pago (soma = TPV da tela).
            sheet.Cell(row, 10).Value = line.Status == "Paid" ? line.LineTotal : 0m;
            sheet.Cell(row, 11).Value = line.IsSynthetic ? T("Sintético", "Synthetic") : T("Real", "Real");
        }

        if (lines.Count == 0)
        {
            // Tabela do Excel precisa de ao menos uma linha de dados.
            row = 2;
        }

        var table = sheet.Range(1, 1, row, 11).CreateTable(en ? "SalesData" : "DadosVendas");
        table.Theme = XLTableTheme.TableStyleLight9;
        sheet.Column(1).Style.NumberFormat.Format = DateFormat;
        sheet.Column(2).Style.NumberFormat.Format = DateFormat;
        sheet.Column(7).Style.NumberFormat.Format = Integer;
        sheet.Column(8).Style.NumberFormat.Format = Money;
        sheet.Column(9).Style.NumberFormat.Format = Money;
        sheet.Column(10).Style.NumberFormat.Format = Money;
        Finish(sheet, 1);
        return table;
    }

    private static void Pivots(XLWorkbook workbook, IXLTable data, bool en)
    {
        string T(string pt, string english) => en ? english : pt;
        var c = Columns.For(en);

        // 1. Receita paga por produto × semana, com filtro de origem (real/sintético).
        var weekly = workbook.AddWorksheet(T("Dinâmica produto × semana", "Pivot product × week"));
        weekly.Cell(1, 1).Value = T("Receita paga por produto e semana. Arraste os campos para montar outra visão.",
            "Paid revenue by product and week. Drag the fields to build another view.");
        weekly.Cell(1, 1).Style.Font.SetItalic();
        weekly.Cell(2, 1).Value = RefreshHint(en);
        weekly.Cell(2, 1).Style.Font.SetFontColor(XLColor.Gray);
        var byWeek = weekly.PivotTables.Add(T("ProdutoPorSemana", "ProductByWeek"), weekly.Cell(4, 1), data);
        byWeek.ReportFilters.Add(c.Origin);
        byWeek.RowLabels.Add(c.Product);
        byWeek.ColumnLabels.Add(c.Week);
        byWeek.Values.Add(c.PaidRevenue, T("Receita paga ", "Paid revenue ")).SetSummaryFormula(XLPivotSummary.Sum).NumberFormat.Format = Money;
        byWeek.PivotCache.SetRefreshDataOnOpen(true);

        // 2. Por dia da semana: receita paga e itens, e o status dos itens.
        var weekdays = workbook.AddWorksheet(T("Dinâmica dia da semana", "Pivot weekday"));
        weekdays.Cell(1, 1).Value = T("Receita paga e itens por dia da semana e status do pedido.",
            "Paid revenue and items by weekday and order status.");
        weekdays.Cell(1, 1).Style.Font.SetItalic();
        weekdays.Cell(2, 1).Value = RefreshHint(en);
        weekdays.Cell(2, 1).Style.Font.SetFontColor(XLColor.Gray);
        var byWeekday = weekdays.PivotTables.Add(T("DiaDaSemana", "Weekday"), weekdays.Cell(4, 1), data);
        byWeekday.ReportFilters.Add(c.Origin);
        byWeekday.RowLabels.Add(c.Weekday);
        byWeekday.ColumnLabels.Add(c.Status);
        byWeekday.Values.Add(c.Quantity, T("Itens ", "Items ")).SetSummaryFormula(XLPivotSummary.Sum).NumberFormat.Format = Integer;
        byWeekday.PivotCache.SetRefreshDataOnOpen(true);
    }

    // O Excel monta a tabela dinâmica ao abrir (refreshOnLoad); se um leitor não fizer isso, basta atualizar.
    private static string RefreshHint(bool en) => en
        ? "If the table looks empty, right-click it and choose Refresh."
        : "Se a tabela aparecer vazia, clique nela com o botão direito e escolha Atualizar.";

    // ---------- formatação ----------

    // Datas no horário de Brasília, como na tela (o Excel não guarda fuso).
    private static DateTime Local(DateTimeOffset at) => at.ToOffset(BusinessCalendar.Offset).DateTime;

    private static void Header(IXLWorksheet sheet, int row, params string[] titles)
    {
        for (var i = 0; i < titles.Length; i++)
        {
            var cell = sheet.Cell(row, i + 1);
            cell.Value = titles[i];
            cell.Style.Font.SetBold();
            cell.Style.Fill.SetBackgroundColor(XLColor.FromHtml("#eef1f6"));
            cell.Style.Border.SetBottomBorder(XLBorderStyleValues.Thin);
        }
    }

    private static void Number(IXLCell cell, decimal? value, string format)
    {
        if (value is not { } v)
        {
            cell.Value = "—";
            cell.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
            return;
        }
        cell.Value = v;
        cell.Style.NumberFormat.Format = format;
    }

    // Congela o cabeçalho e ajusta a largura das colunas pelo texto mais longo. A largura é
    // calculada pelo número de caracteres, sem medir fonte: o contêiner não tem fontes instaladas.
    private static void Finish(IXLWorksheet sheet, int headerRow, int[]? skipRows = null)
    {
        sheet.SheetView.FreezeRows(headerRow);
        var skip = skipRows ?? [];
        foreach (var column in sheet.ColumnsUsed())
        {
            var longest = column.CellsUsed()
                .Where(c => !skip.Contains(c.Address.RowNumber))
                .Select(c => c.GetFormattedString().Length)
                .DefaultIfEmpty(8)
                .Max();
            column.Width = Math.Clamp(longest + 3, 10, 60);
        }
    }
}
