using System.Data;
using System.Globalization;
using Analytics.Api.Features.Elt;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace Analytics.Api.Features.Dashboard;

// Consulta do dashboard executivo: uma ida ao banco, vários conjuntos de resultado.
// As definições de cada métrica estão em docs/analytics/metricas.md (e na própria tela).
public sealed class DashboardQuery(IConfiguration configuration, IOptions<EltOptions> options, TimeProvider clock)
{
    // Tempo para o fluxo assíncrono (filas) terminar antes de cobrar consistência entre fontes.
    public static readonly TimeSpan SettleTime = TimeSpan.FromMinutes(5);

    // Unknown parado há mais que isso: a reconciliação deveria ter resolvido (ADR 0003).
    public static readonly TimeSpan UnknownLimit = TimeSpan.FromMinutes(60);

    private const string Sql = """
        -- 1. Pedidos: período atual (Cur = 1) e anterior (Cur = 0).
        SELECT CASE WHEN o.CreatedAt >= @from THEN 1 ELSE 0 END,
               COUNT_BIG(*),
               SUM(CASE WHEN o.Status = 'Paid' THEN 1 ELSE 0 END),
               SUM(CASE WHEN o.Status = 'Cancelled' THEN 1 ELSE 0 END),
               ISNULL(SUM(CASE WHEN o.Status = 'Paid' THEN o.Total END), 0),
               COUNT(DISTINCT o.CustomerId)
        FROM dw.FactOrder o
        WHERE o.CreatedAt >= @prevFrom AND o.CreatedAt < @to AND (@synthetic = 1 OR o.IsSynthetic = 0)
        GROUP BY CASE WHEN o.CreatedAt >= @from THEN 1 ELSE 0 END;

        -- 2. Pagamentos: aprovados, recusados, que passaram por Unknown e destes os já resolvidos.
        SELECT CASE WHEN p.CreatedAt >= @from THEN 1 ELSE 0 END,
               SUM(CASE WHEN p.Status = 'Paid' THEN 1 ELSE 0 END),
               SUM(CASE WHEN p.Status = 'Failed' THEN 1 ELSE 0 END),
               SUM(CASE WHEN p.WasUnknown = 1 THEN 1 ELSE 0 END),
               SUM(CASE WHEN p.WasUnknown = 1 AND p.Status IN ('Paid', 'Failed') THEN 1 ELSE 0 END)
        FROM dw.FactPayment p
        WHERE p.CreatedAt >= @prevFrom AND p.CreatedAt < @to AND (@synthetic = 1 OR p.IsSynthetic = 0)
        GROUP BY CASE WHEN p.CreatedAt >= @from THEN 1 ELSE 0 END;

        -- 3. Tempo do pedido até pago (segundos): p50 e p95, por período.
        SELECT DISTINCT x.Cur,
               PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY x.Seconds) OVER (PARTITION BY x.Cur),
               PERCENTILE_CONT(0.95) WITHIN GROUP (ORDER BY x.Seconds) OVER (PARTITION BY x.Cur)
        FROM (
            SELECT CASE WHEN o.CreatedAt >= @from THEN 1 ELSE 0 END AS Cur,
                   DATEDIFF_BIG(millisecond, o.CreatedAt, o.PaidAt) / 1000.0 AS Seconds
            FROM dw.FactOrder o
            WHERE o.Status = 'Paid' AND o.PaidAt IS NOT NULL
              AND o.CreatedAt >= @prevFrom AND o.CreatedAt < @to AND (@synthetic = 1 OR o.IsSynthetic = 0)
        ) x;

        -- 4. Série diária de pedidos (dia de negócio, horário de Brasília).
        SELECT CAST(SWITCHOFFSET(o.CreatedAt, '-03:00') AS date),
               COUNT_BIG(*),
               SUM(CASE WHEN o.Status = 'Paid' THEN 1 ELSE 0 END),
               ISNULL(SUM(CASE WHEN o.Status = 'Paid' THEN o.Total END), 0)
        FROM dw.FactOrder o
        WHERE o.CreatedAt >= @from AND o.CreatedAt < @to AND (@synthetic = 1 OR o.IsSynthetic = 0)
        GROUP BY CAST(SWITCHOFFSET(o.CreatedAt, '-03:00') AS date);

        -- 5. Aprovação por dia.
        SELECT CAST(SWITCHOFFSET(p.CreatedAt, '-03:00') AS date),
               SUM(CASE WHEN p.Status = 'Paid' THEN 1 ELSE 0 END),
               SUM(CASE WHEN p.Status IN ('Paid', 'Failed') THEN 1 ELSE 0 END)
        FROM dw.FactPayment p
        WHERE p.CreatedAt >= @from AND p.CreatedAt < @to AND (@synthetic = 1 OR p.IsSynthetic = 0)
        GROUP BY CAST(SWITCHOFFSET(p.CreatedAt, '-03:00') AS date);

        -- 6. Pedidos por status.
        SELECT o.Status, COUNT_BIG(*)
        FROM dw.FactOrder o
        WHERE o.CreatedAt >= @from AND o.CreatedAt < @to AND (@synthetic = 1 OR o.IsSynthetic = 0)
        GROUP BY o.Status;

        -- 7. Funil: criado -> pagamento pedido -> pago.
        SELECT COUNT_BIG(*),
               SUM(CASE WHEN p.OrderId IS NOT NULL THEN 1 ELSE 0 END),
               SUM(CASE WHEN o.Status = 'Paid' THEN 1 ELSE 0 END)
        FROM dw.FactOrder o
        LEFT JOIN (SELECT DISTINCT OrderId FROM dw.FactPayment) p ON p.OrderId = o.OrderId
        WHERE o.CreatedAt >= @from AND o.CreatedAt < @to AND (@synthetic = 1 OR o.IsSynthetic = 0);

        -- 8. Produtos mais vendidos (receita de pedidos pagos).
        SELECT TOP (5) l.Sku, SUM(CAST(l.Quantity AS bigint)), SUM(l.LineTotal)
        FROM dw.FactOrderLine l
        JOIN dw.FactOrder o ON o.OrderId = l.OrderId
        WHERE o.Status = 'Paid' AND o.CreatedAt >= @from AND o.CreatedAt < @to AND (@synthetic = 1 OR o.IsSynthetic = 0)
        GROUP BY l.Sku
        ORDER BY SUM(l.LineTotal) DESC;

        -- 9. Média por dia da semana (dimensão de data).
        SELECT d.DayOfWeek,
               CAST(COUNT_BIG(*) AS decimal(18, 2)) / COUNT(DISTINCT o.CreatedDateKey),
               ISNULL(SUM(CASE WHEN o.Status = 'Paid' THEN o.Total END), 0) / COUNT(DISTINCT o.CreatedDateKey)
        FROM dw.FactOrder o
        JOIN dw.DimDate d ON d.DateKey = o.CreatedDateKey
        WHERE o.CreatedAt >= @from AND o.CreatedAt < @to AND (@synthetic = 1 OR o.IsSynthetic = 0)
        GROUP BY d.DayOfWeek;

        -- 10. Frescor: última carga bem-sucedida de cada fonte.
        SELECT r.Source, r.FinishedAt, r.RowsRead, r.SourceRowCount
        FROM etl.Run r
        WHERE r.Id IN (SELECT MAX(Id) FROM etl.Run WHERE Status = 'Succeeded' GROUP BY Source);

        -- 11. Qualidade (só dados reais): contagens, cargas com falha e consistência entre fontes.
        SELECT
            (SELECT COUNT_BIG(*) FROM dw.FactOrder WHERE IsSynthetic = 0),
            (SELECT COUNT_BIG(*) FROM dw.FactPayment WHERE IsSynthetic = 0),
            (SELECT COUNT(*) FROM etl.Run WHERE Status = 'Failed' AND StartedAt >= DATEADD(hour, -24, @now)),
            (SELECT COUNT_BIG(*) FROM dw.FactOrder WHERE IsSynthetic = 1),
            (SELECT COUNT_BIG(*) FROM dw.FactOrder o
             WHERE o.IsSynthetic = 0 AND o.Status = 'Paid' AND o.UpdatedAt < @settle
               AND NOT EXISTS (SELECT 1 FROM dw.FactPayment p WHERE p.OrderId = o.OrderId AND p.Status = 'Paid')),
            (SELECT COUNT_BIG(*) FROM dw.FactPayment p
             WHERE p.IsSynthetic = 0 AND p.Status = 'Paid' AND p.UpdatedAt < @settle
               AND NOT EXISTS (SELECT 1 FROM dw.FactOrder o WHERE o.OrderId = p.OrderId AND o.Status = 'Paid')),
            (SELECT COUNT_BIG(*) FROM dw.FactPayment p
             WHERE p.IsSynthetic = 0 AND p.CreatedAt < @settle
               AND NOT EXISTS (SELECT 1 FROM dw.FactOrder o WHERE o.OrderId = p.OrderId)),
            (SELECT COUNT_BIG(*) FROM dw.FactPayment p
             WHERE p.IsSynthetic = 0 AND p.Status = 'Unknown' AND p.UpdatedAt < @unknownLimit);
        """;

    public async Task<DashboardResponse> GetAsync(int days, bool includeSynthetic, CancellationToken cancellationToken)
    {
        days = Math.Clamp(days, 1, 366);
        var now = clock.GetUtcNow();
        var today = BusinessCalendar.DayOf(now);
        var from = new DateTimeOffset(today.AddDays(-(days - 1)).ToDateTime(TimeOnly.MinValue), BusinessCalendar.Offset);
        var previousFrom = from.AddDays(-days);

        await using var connection = new SqlConnection(configuration.GetConnectionString("Analytics"));
        await connection.OpenAsync(cancellationToken);
        await using var command = WarehouseSql.Command(connection, Sql);
        command.Add("@from", SqlDbType.DateTimeOffset, from);
        command.Add("@prevFrom", SqlDbType.DateTimeOffset, previousFrom);
        command.Add("@to", SqlDbType.DateTimeOffset, now.AddSeconds(1));
        command.Add("@now", SqlDbType.DateTimeOffset, now);
        command.Add("@settle", SqlDbType.DateTimeOffset, now - SettleTime);
        command.Add("@unknownLimit", SqlDbType.DateTimeOffset, now - UnknownLimit);
        command.Add("@synthetic", SqlDbType.Bit, includeSynthetic);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        // 1. Pedidos por período.
        var orders = new Dictionary<int, (long Orders, long Paid, long Cancelled, decimal Tpv, long Customers)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            orders[Int(reader, 0)] = (Long(reader, 1), Long(reader, 2), Long(reader, 3), Dec(reader, 4), Long(reader, 5));
        }

        // 2. Pagamentos por período.
        await reader.NextResultAsync(cancellationToken);
        var payments = new Dictionary<int, (long Paid, long Failed, long Unknown, long Resolved)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            payments[Int(reader, 0)] = (Long(reader, 1), Long(reader, 2), Long(reader, 3), Long(reader, 4));
        }

        // 3. Percentis.
        await reader.NextResultAsync(cancellationToken);
        var percentiles = new Dictionary<int, (decimal P50, decimal P95)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            percentiles[Int(reader, 0)] = ((decimal)reader.GetDouble(1), (decimal)reader.GetDouble(2));
        }

        // 4 e 5. Série diária (dias sem pedido entram com zero).
        await reader.NextResultAsync(cancellationToken);
        var daily = new Dictionary<DateOnly, (long Orders, long Paid, decimal Tpv)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            daily[DateOnly.FromDateTime(reader.GetDateTime(0))] = (Long(reader, 1), Long(reader, 2), Dec(reader, 3));
        }

        await reader.NextResultAsync(cancellationToken);
        var approvalByDay = new Dictionary<DateOnly, decimal?>();
        while (await reader.ReadAsync(cancellationToken))
        {
            approvalByDay[DateOnly.FromDateTime(reader.GetDateTime(0))] = Ratio(Long(reader, 1), Long(reader, 2));
        }

        var series = Enumerable.Range(0, days)
            .Select(i => from.AddDays(i))
            .Select(day => DateOnly.FromDateTime(day.DateTime))
            .Select(day =>
            {
                var point = daily.GetValueOrDefault(day);
                return new DailyPoint(day, point.Orders, point.Paid, point.Tpv, approvalByDay.GetValueOrDefault(day));
            })
            .ToList();

        // 6. Status.
        await reader.NextResultAsync(cancellationToken);
        var statuses = new List<StatusCount>();
        while (await reader.ReadAsync(cancellationToken))
        {
            statuses.Add(new StatusCount(reader.GetString(0), Long(reader, 1)));
        }

        // 7. Funil.
        await reader.NextResultAsync(cancellationToken);
        var funnel = new Funnel(0, 0, 0);
        if (await reader.ReadAsync(cancellationToken))
        {
            funnel = new Funnel(Long(reader, 0), Long(reader, 1), Long(reader, 2));
        }

        // 8. Produtos.
        await reader.NextResultAsync(cancellationToken);
        var products = new List<ProductSales>();
        while (await reader.ReadAsync(cancellationToken))
        {
            products.Add(new ProductSales(reader.GetString(0), Long(reader, 1), Dec(reader, 2)));
        }

        // 9. Dia da semana.
        await reader.NextResultAsync(cancellationToken);
        var weekdays = new List<WeekdayAverage>();
        while (await reader.ReadAsync(cancellationToken))
        {
            weekdays.Add(new WeekdayAverage(Int(reader, 0), Math.Round(Dec(reader, 1), 1), Math.Round(Dec(reader, 2), 2)));
        }

        // 10. Frescor.
        await reader.NextResultAsync(cancellationToken);
        var runs = new Dictionary<string, (DateTimeOffset? At, int? Rows, long? Count)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            runs[reader.GetString(0)] = (
                reader.IsDBNull(1) ? null : reader.GetDateTimeOffset(1),
                reader.IsDBNull(2) ? null : reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3));
        }

        // 11. Qualidade.
        await reader.NextResultAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var realOrders = Long(reader, 0);
        var realPayments = Long(reader, 1);
        var failedRuns = Int(reader, 2);
        var syntheticOrders = Long(reader, 3);
        var paidWithoutPayment = Long(reader, 4);
        var paymentWithoutPaidOrder = Long(reader, 5);
        var orphanPayments = Long(reader, 6);
        var stuckUnknown = Long(reader, 7);

        var sources = new[]
        {
            Freshness(EltJob.OrdersSource, runs, realOrders, now),
            Freshness(EltJob.PaymentsSource, runs, realPayments, now),
        };
        var maxLag = options.Value.IntervalSeconds * 3L;
        var checks = new List<QualityCheck>
        {
            new("freshness", sources.All(s => s.LagSeconds is { } lag && lag <= maxLag), sources.Max(s => s.LagSeconds ?? -1)),
            new("completeness", sources.All(s => s.SourceRowCount is { } count && s.WarehouseRowCount >= count),
                sources.Sum(s => Math.Max(0, (s.SourceRowCount ?? 0) - s.WarehouseRowCount))),
            new("paid-orders-have-paid-payment", paidWithoutPayment == 0, paidWithoutPayment),
            new("paid-payments-have-paid-order", paymentWithoutPaidOrder == 0, paymentWithoutPaidOrder),
            new("payments-have-order", orphanPayments == 0, orphanPayments),
            new("no-stuck-unknown", stuckUnknown == 0, stuckUnknown),
            new("pipeline-runs", failedRuns == 0, failedRuns),
        };

        var current = orders.GetValueOrDefault(1);
        var previous = orders.GetValueOrDefault(0);
        var currentPayments = payments.GetValueOrDefault(1);
        var previousPayments = payments.GetValueOrDefault(0);
        var kpis = new DashboardKpis(
            Tpv: new(current.Tpv, previous.Tpv),
            Orders: new(current.Orders, previous.Orders),
            PaidOrders: new(current.Paid, previous.Paid),
            Conversion: new(Ratio(current.Paid, current.Orders), Ratio(previous.Paid, previous.Orders)),
            Approval: new(
                Ratio(currentPayments.Paid, currentPayments.Paid + currentPayments.Failed),
                Ratio(previousPayments.Paid, previousPayments.Paid + previousPayments.Failed)),
            AverageTicket: new(Divide(current.Tpv, current.Paid), Divide(previous.Tpv, previous.Paid)),
            Customers: new(current.Customers, previous.Customers),
            CancelRate: new(Ratio(current.Cancelled, current.Orders), Ratio(previous.Cancelled, previous.Orders)),
            TimeToPayP50Seconds: new(Round(percentiles, 1, p => p.P50), Round(percentiles, 0, p => p.P50)),
            TimeToPayP95Seconds: new(Round(percentiles, 1, p => p.P95), Round(percentiles, 0, p => p.P95)),
            UnknownSeen: new(currentPayments.Unknown, previousPayments.Unknown),
            UnknownResolved: new(currentPayments.Resolved, previousPayments.Resolved));

        return new DashboardResponse(
            new DashboardPeriod(from, now, previousFrom, days),
            includeSynthetic,
            kpis,
            series,
            statuses,
            funnel,
            products,
            weekdays,
            new DataQuality(sources, failedRuns, syntheticOrders, checks));
    }

    private static SourceFreshness Freshness(
        string source, Dictionary<string, (DateTimeOffset? At, int? Rows, long? Count)> runs, long warehouseRows, DateTimeOffset now)
    {
        if (!runs.TryGetValue(source, out var run) || run.At is null)
        {
            return new SourceFreshness(source, null, null, null, null, warehouseRows);
        }

        return new SourceFreshness(source, run.At, (long)(now - run.At.Value).TotalSeconds, run.Rows, run.Count, warehouseRows);
    }

    private static decimal? Ratio(long part, long whole) => whole == 0 ? null : Math.Round((decimal)part / whole, 4);

    private static decimal? Divide(decimal value, long count) => count == 0 ? null : Math.Round(value / count, 2);

    private static decimal? Round(Dictionary<int, (decimal P50, decimal P95)> values, int period, Func<(decimal P50, decimal P95), decimal> pick) =>
        values.TryGetValue(period, out var value) ? Math.Round(pick(value), 1) : null;

    private static long Long(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? 0 : Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static int Int(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? 0 : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal Dec(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? 0 : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
}
