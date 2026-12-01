using System.Data;
using Microsoft.Data.SqlClient;

namespace Analytics.Api.Features.Elt;

// Pequenos utilitários de SqlClient usados pela carga e pelo dashboard.
public static class WarehouseSql
{
    public static SqlCommand Command(SqlConnection connection, string sql, SqlTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return new SqlCommand(sql, connection, transaction) { CommandTimeout = 120 };
    }

    public static SqlParameter Add(this SqlCommand command, string name, SqlDbType type, object? value)
    {
        ArgumentNullException.ThrowIfNull(command);
        var parameter = command.Parameters.Add(name, type);
        parameter.Value = value ?? DBNull.Value;
        return parameter;
    }

    // Garante as datas do período em dw.DimDate. Dia da semana calculado a partir de um
    // domingo conhecido (07/01/1900): não depende do SET DATEFIRST do servidor.
    public static async Task EnsureDatesAsync(
        SqlConnection connection, SqlTransaction? transaction, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (to < from)
        {
            return;
        }

        await using var command = Command(connection, """
            WITH n AS (
                SELECT TOP (DATEDIFF(day, @from, @to) + 1) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1 AS i
                FROM sys.all_objects a CROSS JOIN sys.all_objects b
            ), d AS (
                SELECT DATEADD(day, i, @from) AS d FROM n
            )
            INSERT dw.DimDate (DateKey, Date, Year, Quarter, Month, Day, DayOfWeek, IsWeekend)
            SELECT YEAR(d) * 10000 + MONTH(d) * 100 + DAY(d), d, YEAR(d), DATEPART(quarter, d), MONTH(d), DAY(d),
                   DATEDIFF(day, '19000107', d) % 7 + 1,
                   CASE WHEN DATEDIFF(day, '19000107', d) % 7 IN (0, 6) THEN 1 ELSE 0 END
            FROM d
            WHERE NOT EXISTS (SELECT 1 FROM dw.DimDate x WHERE x.Date = d.d);
            """, transaction);
        command.Add("@from", SqlDbType.Date, from.ToDateTime(TimeOnly.MinValue));
        command.Add("@to", SqlDbType.Date, to.ToDateTime(TimeOnly.MinValue));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task<long> ScalarLongAsync(SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = Command(connection, sql);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? 0 : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
