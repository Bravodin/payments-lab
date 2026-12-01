using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace Analytics.Api.Features.Elt;

public sealed record EltResult(bool Ran, int Orders, int Payments);

// Carga incremental (ELT) das fontes para o warehouse (ADR 0017).
//
// Marca d'água = rowversion da origem. Toda escrita numa linha (insert ou update) gera um
// rowversion novo e maior; a carga lê só o que passou da última marca. O limite de cima é o
// MIN_ACTIVE_ROWVERSION(): linhas abaixo dele já estão confirmadas. Sem esse limite, uma
// transação mais antiga que confirma depois de uma mais nova seria pulada para sempre.
//
// Cada lote é gravado com MERGE na mesma transação que avança a marca: se cair no meio,
// nada avança e o lote é relido. O MERGE só aplica versões mais novas que a gravada, então
// reler (ou rodar duas vezes) não muda o resultado: a carga é idempotente.
public sealed partial class EltJob(
    IConfiguration configuration,
    IOptions<EltOptions> options,
    TimeProvider clock,
    ILogger<EltJob> logger)
{
    public const string OrdersSource = "sales.orders";
    public const string PaymentsSource = "payments.payments";

    private const string LockResource = "analytics-elt";

    // Nomes em PascalCase: os caminhos do OPENJSON ... WITH diferenciam maiúsculas.
    private static readonly JsonSerializerOptions Json = new();

    private string AnalyticsConnection => Required("Analytics");

    public async Task<EltResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var analytics = new SqlConnection(AnalyticsConnection);
        await analytics.OpenAsync(cancellationToken);

        // Uma carga por vez, mesmo com mais de uma réplica: trava de aplicação no próprio SQL.
        if (!await TryLockAsync(analytics, cancellationToken))
        {
            LogSkipped(logger);
            return new EltResult(false, 0, 0);
        }

        try
        {
            var orders = await LoadAsync(analytics, OrdersSource, Required("Sales"), ReadOrdersAsync, MergeOrdersAsync,
                "SELECT COUNT_BIG(*) FROM dbo.Orders", cancellationToken);
            var payments = await LoadAsync(analytics, PaymentsSource, Required("Payments"), ReadPaymentsAsync, MergePaymentsAsync,
                "SELECT COUNT_BIG(*) FROM dbo.Payments", cancellationToken);
            LogLoaded(logger, orders, payments);
            return new EltResult(true, orders, payments);
        }
        finally
        {
            await using var release = WarehouseSql.Command(analytics,
                "EXEC sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';");
            release.Add("@resource", SqlDbType.NVarChar, LockResource);
            await release.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private async Task<int> LoadAsync<TRow>(
        SqlConnection analytics,
        string source,
        string sourceConnectionString,
        Func<SqlConnection, long, long, int, CancellationToken, Task<IReadOnlyList<TRow>>> read,
        Func<SqlConnection, SqlTransaction, IReadOnlyList<TRow>, CancellationToken, Task<long>> merge,
        string countSql,
        CancellationToken cancellationToken)
    {
        var runId = await StartRunAsync(analytics, source, cancellationToken);
        var loaded = 0;
        try
        {
            await using var origin = new SqlConnection(sourceConnectionString);
            await origin.OpenAsync(cancellationToken);

            // Contagem antes do limite: todas essas linhas têm rowversion abaixo dele.
            var sourceCount = await WarehouseSql.ScalarLongAsync(origin, countSql, cancellationToken);
            var upper = await WarehouseSql.ScalarLongAsync(origin, "SELECT CAST(MIN_ACTIVE_ROWVERSION() AS bigint);", cancellationToken);
            var batchSize = Math.Max(1, options.Value.BatchSize);

            while (true)
            {
                var watermark = await GetWatermarkAsync(analytics, source, cancellationToken);
                var rows = await read(origin, watermark, upper, batchSize, cancellationToken);
                if (rows.Count == 0)
                {
                    break;
                }

                await using var transaction = (SqlTransaction)await analytics.BeginTransactionAsync(cancellationToken);
                var newWatermark = await merge(analytics, transaction, rows, cancellationToken);
                await SetWatermarkAsync(analytics, transaction, source, newWatermark, cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                loaded += rows.Count;
                if (rows.Count < batchSize)
                {
                    break;
                }
            }

            await FinishRunAsync(analytics, runId, loaded, sourceCount, "Succeeded", null, cancellationToken);
            return loaded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await FinishRunAsync(analytics, runId, loaded, null, "Failed", exception.Message, CancellationToken.None);
            throw;
        }
    }

    // --- Pedidos (banco Sales) -------------------------------------------------------------

    private sealed record OrderRow(
        Guid OrderId, Guid CustomerId, int CreatedDateKey, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
        string Status, decimal Total, string Currency, int ItemCount, int Units, long SourceVersion);

    private sealed record LineRow(Guid OrderId, int LineNumber, string Sku, int Quantity, decimal UnitPrice);

    private sealed record OrderBatch(OrderRow Order, IReadOnlyList<LineRow> Lines);

    private static async Task<IReadOnlyList<OrderBatch>> ReadOrdersAsync(
        SqlConnection sales, long watermark, long upper, int batchSize, CancellationToken cancellationToken)
    {
        var orders = new List<(Guid Id, Guid Customer, decimal Total, string Currency, string Status, DateTimeOffset Created, DateTimeOffset Updated, long Version)>();
        await using (var command = WarehouseSql.Command(sales, """
            SELECT TOP (@batch) o.Id, o.CustomerId, o.Total, o.Currency, o.Status, o.CreatedAt, o.UpdatedAt,
                   CAST(o.RowVersion AS bigint)
            FROM dbo.Orders o
            WHERE o.RowVersion > CAST(@from AS binary(8)) AND o.RowVersion < CAST(@upper AS binary(8))
            ORDER BY o.RowVersion;
            """))
        {
            command.Add("@batch", SqlDbType.Int, batchSize);
            command.Add("@from", SqlDbType.BigInt, watermark);
            command.Add("@upper", SqlDbType.BigInt, upper);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                orders.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetDecimal(2), reader.GetString(3).Trim(),
                    reader.GetString(4), reader.GetDateTimeOffset(5), reader.GetDateTimeOffset(6), reader.GetInt64(7)));
            }
        }

        if (orders.Count == 0)
        {
            return [];
        }

        // Itens dos pedidos do lote (não mudam depois de criados).
        var lines = new Dictionary<Guid, List<LineRow>>();
        await using (var command = WarehouseSql.Command(sales, """
            SELECT i.OrderId, i.Sku, i.Quantity, i.UnitPrice
            FROM dbo.OrderItems i
            WHERE i.OrderId IN (SELECT value FROM OPENJSON(@ids) WITH (value uniqueidentifier '$'))
            ORDER BY i.OrderId, i.Id;
            """))
        {
            command.Add("@ids", SqlDbType.NVarChar, JsonSerializer.Serialize(orders.Select(o => o.Id)));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var orderId = reader.GetGuid(0);
                if (!lines.TryGetValue(orderId, out var list))
                {
                    lines[orderId] = list = [];
                }

                list.Add(new LineRow(orderId, list.Count + 1, reader.GetString(1), reader.GetInt32(2), reader.GetDecimal(3)));
            }
        }

        return [.. orders.Select(o =>
        {
            var orderLines = lines.GetValueOrDefault(o.Id) ?? [];
            var row = new OrderRow(o.Id, o.Customer, Warehouse.DimDate.KeyOf(BusinessCalendar.DayOf(o.Created)), o.Created,
                o.Updated, o.Status, o.Total, o.Currency, orderLines.Count, orderLines.Sum(l => l.Quantity), o.Version);
            return new OrderBatch(row, orderLines);
        })];
    }

    private async Task<long> MergeOrdersAsync(
        SqlConnection analytics, SqlTransaction transaction, IReadOnlyList<OrderBatch> batch, CancellationToken cancellationToken)
    {
        await WarehouseSql.EnsureDatesAsync(analytics, transaction,
            batch.Min(b => BusinessCalendar.DayOf(b.Order.CreatedAt)),
            batch.Max(b => BusinessCalendar.DayOf(b.Order.CreatedAt)), cancellationToken);

        await using (var command = WarehouseSql.Command(analytics, """
            MERGE dw.FactOrder WITH (HOLDLOCK) AS t
            USING (
                SELECT * FROM OPENJSON(@rows) WITH (
                    OrderId uniqueidentifier, CustomerId uniqueidentifier, CreatedDateKey int,
                    CreatedAt datetimeoffset, UpdatedAt datetimeoffset, Status varchar(20), Total decimal(18, 2),
                    Currency char(3), ItemCount int, Units int, SourceVersion bigint)
            ) AS s
            ON t.OrderId = s.OrderId
            WHEN MATCHED AND s.SourceVersion > t.SourceVersion THEN UPDATE SET
                t.UpdatedAt = s.UpdatedAt,
                t.Status = s.Status,
                t.PaidAt = COALESCE(t.PaidAt, CASE WHEN s.Status = 'Paid' THEN s.UpdatedAt END),
                t.SourceVersion = s.SourceVersion,
                t.LoadedAt = @now
            WHEN NOT MATCHED THEN INSERT
                (OrderId, CustomerId, CreatedDateKey, CreatedAt, UpdatedAt, PaidAt, Status, Total, Currency,
                 ItemCount, Units, IsSynthetic, SourceVersion, LoadedAt)
            VALUES
                (s.OrderId, s.CustomerId, s.CreatedDateKey, s.CreatedAt, s.UpdatedAt,
                 CASE WHEN s.Status = 'Paid' THEN s.UpdatedAt END, s.Status, s.Total, s.Currency,
                 s.ItemCount, s.Units, 0, s.SourceVersion, @now);
            """, transaction))
        {
            command.Add("@rows", SqlDbType.NVarChar, JsonSerializer.Serialize(batch.Select(b => b.Order), Json));
            command.Add("@now", SqlDbType.DateTimeOffset, clock.GetUtcNow());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var command = WarehouseSql.Command(analytics, """
            INSERT dw.FactOrderLine (OrderId, LineNumber, Sku, Quantity, UnitPrice, LineTotal, IsSynthetic)
            SELECT s.OrderId, s.LineNumber, s.Sku, s.Quantity, s.UnitPrice, s.Quantity * s.UnitPrice, 0
            FROM OPENJSON(@lines) WITH (
                OrderId uniqueidentifier, LineNumber int, Sku nvarchar(50), Quantity int, UnitPrice decimal(18, 2)) AS s
            WHERE NOT EXISTS (
                SELECT 1 FROM dw.FactOrderLine l WHERE l.OrderId = s.OrderId AND l.LineNumber = s.LineNumber);
            """, transaction))
        {
            command.Add("@lines", SqlDbType.NVarChar, JsonSerializer.Serialize(batch.SelectMany(b => b.Lines), Json));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        return batch.Max(b => b.Order.SourceVersion);
    }

    // --- Pagamentos (banco Payments) -------------------------------------------------------

    private sealed record PaymentRow(
        Guid PaymentId, Guid OrderId, int CreatedDateKey, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
        string Status, decimal Amount, string Currency, long SourceVersion);

    private static async Task<IReadOnlyList<PaymentRow>> ReadPaymentsAsync(
        SqlConnection payments, long watermark, long upper, int batchSize, CancellationToken cancellationToken)
    {
        var rows = new List<PaymentRow>();
        await using var command = WarehouseSql.Command(payments, """
            SELECT TOP (@batch) p.Id, p.OrderId, p.CreatedAt, p.UpdatedAt, p.Status, p.Amount, p.Currency,
                   CAST(p.RowVersion AS bigint)
            FROM dbo.Payments p
            WHERE p.RowVersion > CAST(@from AS binary(8)) AND p.RowVersion < CAST(@upper AS binary(8))
            ORDER BY p.RowVersion;
            """);
        command.Add("@batch", SqlDbType.Int, batchSize);
        command.Add("@from", SqlDbType.BigInt, watermark);
        command.Add("@upper", SqlDbType.BigInt, upper);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var created = reader.GetDateTimeOffset(2);
            rows.Add(new PaymentRow(reader.GetGuid(0), reader.GetGuid(1), Warehouse.DimDate.KeyOf(BusinessCalendar.DayOf(created)),
                created, reader.GetDateTimeOffset(3), reader.GetString(4), reader.GetDecimal(5), reader.GetString(6).Trim(),
                reader.GetInt64(7)));
        }

        return rows;
    }

    private async Task<long> MergePaymentsAsync(
        SqlConnection analytics, SqlTransaction transaction, IReadOnlyList<PaymentRow> batch, CancellationToken cancellationToken)
    {
        await WarehouseSql.EnsureDatesAsync(analytics, transaction,
            batch.Min(p => BusinessCalendar.DayOf(p.CreatedAt)),
            batch.Max(p => BusinessCalendar.DayOf(p.CreatedAt)), cancellationToken);

        await using var command = WarehouseSql.Command(analytics, """
            MERGE dw.FactPayment WITH (HOLDLOCK) AS t
            USING (
                SELECT * FROM OPENJSON(@rows) WITH (
                    PaymentId uniqueidentifier, OrderId uniqueidentifier, CreatedDateKey int,
                    CreatedAt datetimeoffset, UpdatedAt datetimeoffset, Status varchar(20), Amount decimal(18, 2),
                    Currency char(3), SourceVersion bigint)
            ) AS s
            ON t.PaymentId = s.PaymentId
            WHEN MATCHED AND s.SourceVersion > t.SourceVersion THEN UPDATE SET
                t.UpdatedAt = s.UpdatedAt,
                t.Status = s.Status,
                t.SettledAt = COALESCE(t.SettledAt, CASE WHEN s.Status IN ('Paid', 'Failed') THEN s.UpdatedAt END),
                t.WasUnknown = CASE WHEN t.WasUnknown = 1 OR s.Status = 'Unknown' THEN 1 ELSE 0 END,
                t.SourceVersion = s.SourceVersion,
                t.LoadedAt = @now
            WHEN NOT MATCHED THEN INSERT
                (PaymentId, OrderId, CreatedDateKey, CreatedAt, UpdatedAt, SettledAt, Status, Amount, Currency,
                 WasUnknown, IsSynthetic, SourceVersion, LoadedAt)
            VALUES
                (s.PaymentId, s.OrderId, s.CreatedDateKey, s.CreatedAt, s.UpdatedAt,
                 CASE WHEN s.Status IN ('Paid', 'Failed') THEN s.UpdatedAt END, s.Status, s.Amount, s.Currency,
                 CASE WHEN s.Status = 'Unknown' THEN 1 ELSE 0 END, 0, s.SourceVersion, @now);
            """, transaction);
        command.Add("@rows", SqlDbType.NVarChar, JsonSerializer.Serialize(batch, Json));
        command.Add("@now", SqlDbType.DateTimeOffset, clock.GetUtcNow());
        await command.ExecuteNonQueryAsync(cancellationToken);

        return batch.Max(p => p.SourceVersion);
    }

    // --- Controle: trava, marca d'água e histórico das cargas ------------------------------

    private static async Task<bool> TryLockAsync(SqlConnection analytics, CancellationToken cancellationToken)
    {
        await using var command = WarehouseSql.Command(analytics, """
            DECLARE @result int;
            EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0;
            SELECT @result;
            """);
        command.Add("@resource", SqlDbType.NVarChar, LockResource);
        var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
        return result >= 0;
    }

    private static async Task<long> GetWatermarkAsync(SqlConnection analytics, string source, CancellationToken cancellationToken)
    {
        await using var command = WarehouseSql.Command(analytics, "SELECT LastVersion FROM etl.Watermark WHERE Source = @source;");
        command.Add("@source", SqlDbType.VarChar, source);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is long version ? version : 0;
    }

    private async Task SetWatermarkAsync(
        SqlConnection analytics, SqlTransaction transaction, string source, long version, CancellationToken cancellationToken)
    {
        await using var command = WarehouseSql.Command(analytics, """
            MERGE etl.Watermark WITH (HOLDLOCK) AS t
            USING (SELECT @source AS Source) AS s ON t.Source = s.Source
            WHEN MATCHED THEN UPDATE SET LastVersion = @version, UpdatedAt = @now
            WHEN NOT MATCHED THEN INSERT (Source, LastVersion, UpdatedAt) VALUES (@source, @version, @now);
            """, transaction);
        command.Add("@source", SqlDbType.VarChar, source);
        command.Add("@version", SqlDbType.BigInt, version);
        command.Add("@now", SqlDbType.DateTimeOffset, clock.GetUtcNow());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<long> StartRunAsync(SqlConnection analytics, string source, CancellationToken cancellationToken)
    {
        await using var command = WarehouseSql.Command(analytics, """
            INSERT etl.Run (Source, StartedAt, RowsRead, Status) OUTPUT inserted.Id VALUES (@source, @now, 0, 'Running');
            """);
        command.Add("@source", SqlDbType.VarChar, source);
        command.Add("@now", SqlDbType.DateTimeOffset, clock.GetUtcNow());
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private async Task FinishRunAsync(
        SqlConnection analytics, long runId, int rows, long? sourceCount, string status, string? error, CancellationToken cancellationToken)
    {
        await using var command = WarehouseSql.Command(analytics, """
            UPDATE etl.Run SET FinishedAt = @now, RowsRead = @rows, SourceRowCount = @count, Status = @status, Error = @error
            WHERE Id = @id;
            """);
        command.Add("@now", SqlDbType.DateTimeOffset, clock.GetUtcNow());
        command.Add("@rows", SqlDbType.Int, rows);
        command.Add("@count", SqlDbType.BigInt, sourceCount);
        command.Add("@status", SqlDbType.VarChar, status);
        command.Add("@error", SqlDbType.NVarChar, error is null ? null : error[..Math.Min(error.Length, 2000)]);
        command.Add("@id", SqlDbType.BigInt, runId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private string Required(string name) =>
        configuration.GetConnectionString(name)
        ?? throw new InvalidOperationException($"ConnectionStrings:{name} não configurada.");

    [LoggerMessage(Level = LogLevel.Information, Message = "Carga já em andamento em outra réplica: pulada.")]
    private static partial void LogSkipped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Carga concluída: {Orders} pedidos e {Payments} pagamentos.")]
    private static partial void LogLoaded(ILogger logger, int orders, int payments);
}
