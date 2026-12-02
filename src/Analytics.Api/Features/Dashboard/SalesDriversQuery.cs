using System.Data;
using System.Globalization;
using Analytics.Api.Features.Elt;
using Microsoft.Data.SqlClient;

namespace Analytics.Api.Features.Dashboard;

// Direcionadores de vendas (AB#66): o que mudou entre o período e o anterior, já calculado.
// Mesmo período e mesmas regras do dashboard (DashboardQuery): pedidos pela data de criação,
// TPV = total dos pedidos pagos, histórico sintético só com a chave ligada.
public sealed class SalesDriversQuery(IConfiguration configuration, TimeProvider clock)
{
    private const string Sql = """
        -- 1. Totais por período (Cur = 1 atual, 0 anterior).
        SELECT CASE WHEN o.CreatedAt >= @from THEN 1 ELSE 0 END,
               COUNT_BIG(*),
               SUM(CASE WHEN o.Status = 'Paid' THEN 1 ELSE 0 END),
               ISNULL(SUM(CASE WHEN o.Status = 'Paid' THEN o.Total END), 0)
        FROM dw.FactOrder o
        WHERE o.CreatedAt >= @prevFrom AND o.CreatedAt < @to AND (@synthetic = 1 OR o.IsSynthetic = 0)
        GROUP BY CASE WHEN o.CreatedAt >= @from THEN 1 ELSE 0 END;

        -- 2. Receita e unidades por produto e período (pedidos pagos).
        SELECT l.Sku,
               CASE WHEN o.CreatedAt >= @from THEN 1 ELSE 0 END,
               SUM(CAST(l.Quantity AS bigint)),
               SUM(l.LineTotal)
        FROM dw.FactOrderLine l
        JOIN dw.FactOrder o ON o.OrderId = l.OrderId
        WHERE o.Status = 'Paid' AND o.CreatedAt >= @prevFrom AND o.CreatedAt < @to
          AND (@synthetic = 1 OR o.IsSynthetic = 0)
        GROUP BY l.Sku, CASE WHEN o.CreatedAt >= @from THEN 1 ELSE 0 END;

        -- 3. Clientes novos × recorrentes (recorrente = já tinha pedido pago antes do início do período).
        SELECT x.Cur, x.Returning, COUNT(DISTINCT x.CustomerId), COUNT_BIG(*), SUM(x.Total)
        FROM (
            SELECT CASE WHEN o.CreatedAt >= @from THEN 1 ELSE 0 END AS Cur,
                   CASE WHEN EXISTS (
                       SELECT 1 FROM dw.FactOrder h
                       WHERE h.CustomerId = o.CustomerId AND h.Status = 'Paid'
                         AND h.CreatedAt < CASE WHEN o.CreatedAt >= @from THEN @from ELSE @prevFrom END
                         AND (@synthetic = 1 OR h.IsSynthetic = 0)) THEN 1 ELSE 0 END AS Returning,
                   o.CustomerId,
                   o.Total
            FROM dw.FactOrder o
            WHERE o.Status = 'Paid' AND o.CreatedAt >= @prevFrom AND o.CreatedAt < @to
              AND (@synthetic = 1 OR o.IsSynthetic = 0)
        ) x
        GROUP BY x.Cur, x.Returning;
        """;

    public async Task<SalesDriversResponse> GetAsync(int days, bool includeSynthetic, CancellationToken cancellationToken)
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
        command.Add("@synthetic", SqlDbType.Bit, includeSynthetic);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var totals = new Dictionary<int, SalesDriversMath.PeriodTotals>();
        while (await reader.ReadAsync(cancellationToken))
        {
            totals[Int(reader, 0)] = new(Long(reader, 1), Long(reader, 2), Dec(reader, 3));
        }

        await reader.NextResultAsync(cancellationToken);
        var products = new Dictionary<string, (long Units, decimal Revenue)[]>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var sku = reader.GetString(0);
            if (!products.TryGetValue(sku, out var byPeriod))
            {
                products[sku] = byPeriod = new (long, decimal)[2];
            }

            byPeriod[Int(reader, 1)] = (Long(reader, 2), Dec(reader, 3));
        }

        await reader.NextResultAsync(cancellationToken);
        // [período, recorrente] -> clientes, pedidos pagos, TPV
        var segments = new (long Customers, long Orders, decimal Tpv)[2, 2];
        while (await reader.ReadAsync(cancellationToken))
        {
            segments[Int(reader, 0), Int(reader, 1)] = (Long(reader, 2), Long(reader, 3), Dec(reader, 4));
        }

        var current = totals.GetValueOrDefault(1);
        var previous = totals.GetValueOrDefault(0);
        var tpv = Change.Of(current.Tpv, previous.Tpv);
        var tpvDelta = current.Tpv - previous.Tpv;

        var productDrivers = products
            .Select(p =>
            {
                var revenue = Change.Of(p.Value[1].Revenue, p.Value[0].Revenue);
                decimal? share = tpvDelta == 0 ? null : Math.Round(revenue.Delta / tpvDelta * 100, 1);
                return new ProductDriver(p.Key, revenue, p.Value[1].Units, p.Value[0].Units, share);
            })
            .OrderByDescending(p => Math.Abs(p.Revenue.Delta))
            .ThenBy(p => p.Sku, StringComparer.Ordinal)
            .ToList();

        CustomerSegment Segment(int returning) => new(
            segments[1, returning].Customers,
            segments[0, returning].Customers,
            Change.Of(segments[1, returning].Orders, segments[0, returning].Orders),
            Change.Of(segments[1, returning].Tpv, segments[0, returning].Tpv));

        var notes = new List<string>();
        if (previous.PaidOrders == 0)
        {
            notes.Add("previous-period-has-no-paid-orders");
        }

        if (current.Orders == 0)
        {
            notes.Add("current-period-has-no-orders");
        }

        return new SalesDriversResponse(
            new DashboardPeriod(from, now, previousFrom, days),
            includeSynthetic,
            SalesDriversMath.Direction(tpvDelta),
            tpv,
            SalesDriversMath.Decompose(current, previous),
            productDrivers,
            new CustomerDrivers(Segment(0), Segment(1)),
            notes);
    }

    private static long Long(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? 0 : Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static int Int(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? 0 : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal Dec(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? 0 : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
}
