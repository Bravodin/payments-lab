namespace Analytics.Api.Features.Dashboard;

public static class DashboardEndpoints
{
    public static IEndpointRouteBuilder MapDashboard(this IEndpointRouteBuilder app)
    {
        // Só leitura. Público pelo API Management, como o resto da lojinha (dados agregados,
        // sem nenhum dado de cliente: só contagens e valores).
        app.MapGet("/analytics/dashboard", GetAsync);
        return app;
    }

    private static async Task<IResult> GetAsync(
        DashboardQuery query,
        CancellationToken cancellationToken,
        int days = 30,
        bool synthetic = true)
    {
        var dashboard = await query.GetAsync(days, synthetic, cancellationToken);
        return Results.Ok(dashboard);
    }
}
