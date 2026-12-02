namespace Analytics.Api.Features.Dashboard;

public static partial class DashboardEndpoints
{
    public static IEndpointRouteBuilder MapDashboard(this IEndpointRouteBuilder app)
    {
        // Só leitura. Público pelo API Management, como o resto da lojinha (dados agregados,
        // sem nenhum dado de cliente: só contagens e valores).
        app.MapGet("/analytics/dashboard", GetAsync);
        // Mesma consulta, em Excel (AB#64): os números da planilha são os da tela.
        app.MapGet("/analytics/dashboard.xlsx", GetExcelAsync);
        // A mesma planilha no SharePoint, com link para o Excel para a web (AB#68).
        app.MapPost("/analytics/dashboard.xlsx/online", OpenOnlineAsync);
        // A mesma planilha por e-mail (AB#69), com limite de envios por hora (o dashboard é público).
        app.MapPost("/analytics/dashboard.xlsx/email", SendEmailAsync).RequireRateLimiting(EmailRateLimit);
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

    public const string EmailRateLimit = "dashboard-email";

    private static async Task<IResult> SendEmailAsync(
        EmailRequest request,
        DashboardQuery query,
        SalesLinesQuery linesQuery,
        IDashboardMailer mailer,
        Microsoft.Extensions.Options.IOptions<EmailOptions> options,
        ILoggerFactory loggers,
        CancellationToken cancellationToken,
        int days = 30,
        bool synthetic = true,
        string? lang = null)
    {
        if (!mailer.Enabled)
        {
            return Results.Json(new { error = "email-disabled" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        var email = request?.Email?.Trim();
        if (!DashboardEmail.IsValid(email))
        {
            return Results.BadRequest(new { error = "invalid-email" });
        }

        var dashboard = await query.GetAsync(days, synthetic, cancellationToken);
        var lines = await linesQuery.GetAsync(dashboard.Period, synthetic, cancellationToken);
        var english = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);
        var workbook = DashboardWorkbook.Build(dashboard, english, lines);
        try
        {
            await mailer.SendAsync(DashboardEmail.Build(options.Value.Sender!, email!, dashboard, workbook, english), cancellationToken);
            return Results.Accepted(value: new { sent = true });
        }
        catch (Azure.RequestFailedException ex)
        {
            // Sem o endereço no log: só o status e o código do Communication Services.
            LogEmailFailed(loggers.CreateLogger("DashboardEmail"), ex.Status, ex.ErrorCode ?? "");
            return Results.Json(new { error = "email-failed" }, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static async Task<IResult> OpenOnlineAsync(
        DashboardQuery query,
        SalesLinesQuery linesQuery,
        ExcelOnlinePublisher publisher,
        ILoggerFactory loggers,
        CancellationToken cancellationToken,
        int days = 30,
        bool synthetic = true,
        string? lang = null)
    {
        if (!publisher.Enabled)
        {
            return Results.Json(new { error = "excel-online-disabled" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var dashboard = await query.GetAsync(days, synthetic, cancellationToken);
        var lines = await linesQuery.GetAsync(dashboard.Period, synthetic, cancellationToken);
        var english = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);
        var content = DashboardWorkbook.Build(dashboard, english, lines);
        try
        {
            var link = await publisher.PublishAsync(
                ExcelOnlinePublisher.FileName(dashboard.Period.Days, synthetic, english), content, cancellationToken);
            return Results.Ok(new { url = link.Url, expiresAt = link.ExpiresAt, fileName = link.FileName });
        }
        catch (ExcelOnlineException ex)
        {
            LogExcelOnlineFailed(loggers.CreateLogger("ExcelOnline"), ex);
            return Results.Json(new { error = "sharepoint-failed" }, statusCode: StatusCodes.Status502BadGateway);
        }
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Falha ao enviar o dashboard por e-mail: {Status} {Code}")]
    private static partial void LogEmailFailed(ILogger logger, int status, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Falha ao publicar a planilha no SharePoint")]
    private static partial void LogExcelOnlineFailed(ILogger logger, Exception exception);
}
