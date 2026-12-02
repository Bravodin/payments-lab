namespace Analytics.Api.Features.Dashboard;

public static class DashboardEndpoints
{
    public static IEndpointRouteBuilder MapDashboard(this IEndpointRouteBuilder app)
    {
        // Só leitura. Público pelo API Management, como o resto da lojinha (dados agregados,
        // sem nenhum dado de cliente: só contagens e valores).
        app.MapGet("/analytics/dashboard", GetAsync);
        // Mesma consulta, em Excel (AB#64): os números da planilha são os da tela.
        app.MapGet("/analytics/dashboard.xlsx", GetExcelAsync);
        // "Por que as vendas subiram ou caíram?" (AB#66): variações já calculadas, para o
        // agente analista explicar sem fazer conta.
        app.MapGet("/analytics/sales-drivers", GetDriversAsync);
        return app;
    }

    private static async Task<IResult> GetDriversAsync(
        SalesDriversQuery query,
        CancellationToken cancellationToken,
        int days = 30,
        bool synthetic = true) =>
        Results.Ok(await query.GetAsync(days, synthetic, cancellationToken));

    private static async Task<IResult> GetAsync(
        DashboardQuery query,
        CancellationToken cancellationToken,
        int days = 30,
        bool synthetic = true)
    {
        var dashboard = await query.GetAsync(days, synthetic, cancellationToken);
        return Results.Ok(dashboard);
    }

    private static async Task<IResult> GetExcelAsync(
        DashboardQuery query,
        SalesLinesQuery linesQuery,
        CancellationToken cancellationToken,
        int days = 30,
        bool synthetic = true,
        string? lang = null)
    {
        var dashboard = await query.GetAsync(days, synthetic, cancellationToken);
        // Mesmo período do dashboard: a aba Dados e as tabelas dinâmicas batem com a tela (AB#67).
        var lines = await linesQuery.GetAsync(dashboard.Period, synthetic, cancellationToken);
        var english = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);
        return Results.File(
            DashboardWorkbook.Build(dashboard, english, lines),
            DashboardWorkbook.ContentType,
            DashboardWorkbook.FileName(dashboard));
    }
}
