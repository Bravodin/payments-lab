using System.Data;
using System.Globalization;
using Analytics.Api.Features.Elt;
using Microsoft.Data.SqlClient;

namespace Analytics.Api.Features.Dashboard;

// Uma linha por item de pedido do período (AB#67): a base da aba "Dados" e das tabelas dinâmicas
// do Excel. Só o que é preciso para analisar vendas: nenhum id de pedido ou de cliente.
public sealed record SalesLine(
    DateOnly Day,
    int DayOfWeek,
    string Status,
    string Sku,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    bool IsSynthetic);

public sealed class SalesLinesQuery(IConfiguration configuration)
{
    // Mesmo filtro do dashboard (período atual, pela data de criação do pedido, e chave de sintéticos),
    // então a soma da receita dos pedidos pagos bate com o TPV da tela.
    private const string Sql = """
        SELECT CAST(SWITCHOFFSET(o.CreatedAt, '-03:00') AS date), d.DayOfWeek, o.Status,
               l.Sku, l.Quantity, l.UnitPrice, l.LineTotal, o.IsSynthetic
        FROM dw.FactOrderLine l
        JOIN dw.FactOrder o ON o.OrderId = l.OrderId
        JOIN dw.DimDate d ON d.DateKey = o.CreatedDateKey
        WHERE o.CreatedAt >= @from AND o.CreatedAt < @to AND (@synthetic = 1 OR o.IsSynthetic = 0)
        ORDER BY o.CreatedAt, l.LineNumber;
        """;

    public async Task<IReadOnlyList<SalesLine>> GetAsync(DashboardPeriod period, bool includeSynthetic, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);

        await using var connection = new SqlConnection(configuration.GetConnectionString("Analytics"));
        await connection.OpenAsync(cancellationToken);
        await using var command = WarehouseSql.Command(connection, Sql);
        command.Add("@from", SqlDbType.DateTimeOffset, period.From);
        // Igual ao dashboard: inclui o instante em que ele foi calculado.
        command.Add("@to", SqlDbType.DateTimeOffset, period.To.AddSeconds(1));
        command.Add("@synthetic", SqlDbType.Bit, includeSynthetic);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var lines = new List<SalesLine>();
        while (await reader.ReadAsync(cancellationToken))
        {
            lines.Add(new SalesLine(
                DateOnly.FromDateTime(reader.GetDateTime(0)),
                Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetDecimal(5),
                reader.GetDecimal(6),
                reader.GetBoolean(7)));
        }
        return lines;
    }
}
