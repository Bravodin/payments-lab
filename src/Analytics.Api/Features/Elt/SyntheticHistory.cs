using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace Analytics.Api.Features.Elt;

// Histórico sintético para a demonstração: N dias de pedidos e pagamentos até ontem,
// gravados direto no warehouse com IsSynthetic = 1 (nunca nos bancos das APIs).
// Determinístico (semente fixa): o mesmo histórico em qualquer ambiente e em todo teste.
//
// Formas que um analista reconhece: crescimento, sazonalidade semanal, pico na Black Friday
// (27/11/2026) com aprovação um pouco menor (provedor sob carga), clientes recorrentes e
// horários de pico (almoço e noite).
public sealed partial class SyntheticHistory(
    IConfiguration configuration,
    IOptions<EltOptions> options,
    TimeProvider clock,
    ILogger<SyntheticHistory> logger)
{
    public const int Seed = 20261202;

    private static readonly (string Sku, decimal Price, int Weight)[] Catalog =
    [
        ("CAMISETA-P", 59.90m, 3),
        ("BONE", 39.90m, 2),
        ("CANECA", 29.90m, 3),
        ("ADESIVOS", 9.90m, 4),
    ];

    // Peso de cada hora do dia (00h..23h, horário de Brasília).
    private static readonly int[] HourWeights =
        [1, 1, 1, 1, 1, 1, 2, 3, 5, 6, 7, 8, 10, 9, 7, 6, 6, 7, 8, 10, 11, 9, 6, 3];

    // Domingo .. sábado.
    private static readonly double[] WeekdayFactor = [0.85, 0.95, 1.0, 1.0, 1.05, 1.15, 1.10];

    public async Task<int> EnsureAsync(CancellationToken cancellationToken)
    {
        var days = options.Value.SyntheticHistoryDays;
        if (days <= 0)
        {
            return 0;
        }

        await using var connection = new SqlConnection(configuration.GetConnectionString("Analytics"));
        await connection.OpenAsync(cancellationToken);
        if (await WarehouseSql.ScalarLongAsync(connection,
                "SELECT COUNT_BIG(*) FROM dw.FactOrder WHERE IsSynthetic = 1;", cancellationToken) > 0)
        {
            return 0;
        }

        var lastDay = BusinessCalendar.DayOf(clock.GetUtcNow()).AddDays(-1);
        var history = Generate(lastDay.AddDays(-(days - 1)), lastDay, clock.GetUtcNow());

        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await WarehouseSql.EnsureDatesAsync(connection, transaction, lastDay.AddDays(-(days - 1)), lastDay, cancellationToken);
        await BulkAsync(connection, transaction, "dw.FactOrder", history.Orders, cancellationToken);
        await BulkAsync(connection, transaction, "dw.FactOrderLine", history.Lines, cancellationToken);
        await BulkAsync(connection, transaction, "dw.FactPayment", history.Payments, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        LogGenerated(logger, history.Orders.Rows.Count, days);
        return history.Orders.Rows.Count;
    }

    public sealed record History(DataTable Orders, DataTable Lines, DataTable Payments);

    public static History Generate(DateOnly firstDay, DateOnly lastDay, DateTimeOffset loadedAt)
    {
        var random = new Random(Seed);
        var orders = OrdersTable();
        var lines = LinesTable();
        var payments = PaymentsTable();

        var customers = Enumerable.Range(0, 2500).Select(_ => NewGuid(random)).ToArray();
        var totalWeight = Catalog.Sum(c => c.Weight);
        var hourTotal = HourWeights.Sum();
        var dayIndex = 0;

        for (var day = firstDay; day <= lastDay; day = day.AddDays(1), dayIndex++)
        {
            var (volumeFactor, approval, unknownRate) = Campaign(day);
            var expected = 95 * (1 + (0.006 * dayIndex)) * WeekdayFactor[(int)day.DayOfWeek] * volumeFactor
                * (0.85 + (random.NextDouble() * 0.3));
            var count = (int)Math.Round(expected);

            for (var n = 0; n < count; n++)
            {
                var createdAt = new DateTimeOffset(day.ToDateTime(new TimeOnly(PickHour(random, hourTotal), random.Next(60), random.Next(60))),
                    BusinessCalendar.Offset);
                var orderId = NewGuid(random);

                // Itens: 1 a 3 produtos diferentes, quantidades pequenas.
                var lineCount = 1 + (random.NextDouble() < 0.35 ? 1 : 0) + (random.NextDouble() < 0.10 ? 1 : 0);
                var chosen = new List<(string Sku, decimal Price)>();
                while (chosen.Count < lineCount)
                {
                    var product = PickProduct(random, totalWeight);
                    if (!chosen.Contains(product))
                    {
                        chosen.Add(product);
                    }
                }

                decimal total = 0;
                var units = 0;
                for (var i = 0; i < chosen.Count; i++)
                {
                    var quantity = random.NextDouble() < 0.75 ? 1 : random.Next(2, 4);
                    total += quantity * chosen[i].Price;
                    units += quantity;
                    lines.Rows.Add(orderId, i + 1, chosen[i].Sku, quantity, chosen[i].Price, quantity * chosen[i].Price, true);
                }

                // Clientes recorrentes: poucos compram muito, muitos compram pouco.
                var customer = customers[(int)(customers.Length * Math.Pow(random.NextDouble(), 1.6))];
                var dateKey = Warehouse.DimDate.KeyOf(day);

                if (random.NextDouble() < 0.02)
                {
                    // Cancelado antes do pagamento: sem registro de pagamento.
                    var cancelledAt = createdAt.AddMinutes(random.Next(2, 30));
                    orders.Rows.Add(orderId, customer, dateKey, createdAt, cancelledAt, DBNull.Value, "Cancelled",
                        total, "BRL", chosen.Count, units, true, 0L, loadedAt);
                    continue;
                }

                var paymentCreated = createdAt.AddMilliseconds(random.Next(300, 1500));
                var wasUnknown = random.NextDouble() < unknownRate;
                var paid = random.NextDouble() < approval;
                // Tempo até o provedor responder: em torno de 3,5 s; timeouts resolvidos
                // pela reconciliação levam de 5 a 30 minutos.
                var seconds = wasUnknown
                    ? random.Next(300, 1800)
                    : Math.Clamp(Math.Exp(Math.Log(3.5) + (Normal(random) * 0.6)), 0.8, 60);
                var settledAt = paymentCreated.AddSeconds(seconds);
                var orderUpdated = settledAt.AddMilliseconds(random.Next(200, 1200));

                payments.Rows.Add(NewGuid(random), orderId, dateKey, paymentCreated, settledAt, settledAt,
                    paid ? "Paid" : "Failed", total, "BRL", wasUnknown, true, 0L, loadedAt);
                orders.Rows.Add(orderId, customer, dateKey, createdAt, orderUpdated, paid ? orderUpdated : DBNull.Value,
                    paid ? "Paid" : "PaymentFailed", total, "BRL", chosen.Count, units, true, 0L, loadedAt);
            }
        }

        return new History(orders, lines, payments);
    }

    // Black Friday 2026 (27/11) até a Cyber Monday (30/11): mais pedidos, provedor sob carga.
    private static (double Volume, double Approval, double UnknownRate) Campaign(DateOnly day) => (day.Month, day.Day) switch
    {
        (11, 27) => (2.6, 0.87, 0.05),
        (11, 28) => (1.8, 0.89, 0.04),
        (11, 29) => (1.5, 0.90, 0.03),
        (11, 30) => (2.0, 0.89, 0.04),
        _ => (1.0, 0.93, 0.02),
    };

    private static int PickHour(Random random, int total)
    {
        var pick = random.Next(total);
        for (var hour = 0; hour < HourWeights.Length; hour++)
        {
            pick -= HourWeights[hour];
            if (pick < 0)
            {
                return hour;
            }
        }

        return 23;
    }

    private static (string Sku, decimal Price) PickProduct(Random random, int total)
    {
        var pick = random.Next(total);
        foreach (var product in Catalog)
        {
            pick -= product.Weight;
            if (pick < 0)
            {
                return (product.Sku, product.Price);
            }
        }

        return (Catalog[^1].Sku, Catalog[^1].Price);
    }

    private static double Normal(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());

    private static Guid NewGuid(Random random)
    {
        Span<byte> bytes = stackalloc byte[16];
        random.NextBytes(bytes);
        return new Guid(bytes);
    }

    private static DataTable OrdersTable()
    {
        var table = new DataTable { Locale = System.Globalization.CultureInfo.InvariantCulture };
        table.Columns.Add("OrderId", typeof(Guid));
        table.Columns.Add("CustomerId", typeof(Guid));
        table.Columns.Add("CreatedDateKey", typeof(int));
        table.Columns.Add("CreatedAt", typeof(DateTimeOffset));
        table.Columns.Add("UpdatedAt", typeof(DateTimeOffset));
        table.Columns.Add("PaidAt", typeof(DateTimeOffset));
        table.Columns.Add("Status", typeof(string));
        table.Columns.Add("Total", typeof(decimal));
        table.Columns.Add("Currency", typeof(string));
        table.Columns.Add("ItemCount", typeof(int));
        table.Columns.Add("Units", typeof(int));
        table.Columns.Add("IsSynthetic", typeof(bool));
        table.Columns.Add("SourceVersion", typeof(long));
        table.Columns.Add("LoadedAt", typeof(DateTimeOffset));
        return table;
    }

    private static DataTable LinesTable()
    {
        var table = new DataTable { Locale = System.Globalization.CultureInfo.InvariantCulture };
        table.Columns.Add("OrderId", typeof(Guid));
        table.Columns.Add("LineNumber", typeof(int));
        table.Columns.Add("Sku", typeof(string));
        table.Columns.Add("Quantity", typeof(int));
        table.Columns.Add("UnitPrice", typeof(decimal));
        table.Columns.Add("LineTotal", typeof(decimal));
        table.Columns.Add("IsSynthetic", typeof(bool));
        return table;
    }

    private static DataTable PaymentsTable()
    {
        var table = new DataTable { Locale = System.Globalization.CultureInfo.InvariantCulture };
        table.Columns.Add("PaymentId", typeof(Guid));
        table.Columns.Add("OrderId", typeof(Guid));
        table.Columns.Add("CreatedDateKey", typeof(int));
        table.Columns.Add("CreatedAt", typeof(DateTimeOffset));
        table.Columns.Add("UpdatedAt", typeof(DateTimeOffset));
        table.Columns.Add("SettledAt", typeof(DateTimeOffset));
        table.Columns.Add("Status", typeof(string));
        table.Columns.Add("Amount", typeof(decimal));
        table.Columns.Add("Currency", typeof(string));
        table.Columns.Add("WasUnknown", typeof(bool));
        table.Columns.Add("IsSynthetic", typeof(bool));
        table.Columns.Add("SourceVersion", typeof(long));
        table.Columns.Add("LoadedAt", typeof(DateTimeOffset));
        return table;
    }

    private static async Task BulkAsync(
        SqlConnection connection, SqlTransaction transaction, string table, DataTable rows, CancellationToken cancellationToken)
    {
        using var bulk = new SqlBulkCopy(connection, SqlBulkCopyOptions.CheckConstraints, transaction)
        {
            DestinationTableName = table,
            BatchSize = 5000,
            BulkCopyTimeout = 300,
        };
        foreach (DataColumn column in rows.Columns)
        {
            bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
        }

        await bulk.WriteToServerAsync(rows, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Histórico sintético gerado: {Orders} pedidos em {Days} dias.")]
    private static partial void LogGenerated(ILogger logger, int orders, int days);
}
