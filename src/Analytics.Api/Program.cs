using Analytics.Api;
using Analytics.Api.Features.Dashboard;
using Analytics.Api.Features.Elt;
using Analytics.Api.Features.Warehouse;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// OpenTelemetry -> Application Insights (só se APPLICATIONINSIGHTS_CONNECTION_STRING estiver configurada).
builder.AddTelemetry();

builder.Services.AddOpenApi();

// Banco Analytics (warehouse, próprio deste serviço). Sales e Payments só são lidos pela
// carga, com uma identidade que só tem SELECT nas tabelas de origem (ADR 0017).
var connectionString = builder.Configuration.GetConnectionString("Analytics")
    ?? throw new InvalidOperationException(
        "ConnectionStrings:Analytics não configurada. Localmente: dotnet user-secrets (veja o README).");
builder.Services.AddDbContext<AnalyticsDbContext>(options =>
    options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));

builder.Services.AddHealthChecks()
    .AddDbContextCheck<AnalyticsDbContext>("sql", tags: [HealthEndpoints.ReadyTag]);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddOptions<EltOptions>().Bind(builder.Configuration.GetSection(EltOptions.SectionName));
builder.Services.AddScoped<EltJob>();
builder.Services.AddScoped<SyntheticHistory>();
builder.Services.AddScoped<DashboardQuery>();
builder.Services.AddScoped<SalesDriversQuery>();
builder.Services.AddScoped<SalesLinesQuery>();

// Excel Online (AB#68): SharePoint pelo Graph com a identidade da carga. Sem ExcelOnline:Site, desligado.
builder.Services.AddOptions<ExcelOnlineOptions>().Bind(builder.Configuration.GetSection(ExcelOnlineOptions.SectionName));
builder.Services.AddSingleton<Azure.Core.TokenCredential>(_ => new Azure.Identity.DefaultAzureCredential());
builder.Services.AddHttpClient<ExcelOnlinePublisher>(client => client.Timeout = TimeSpan.FromSeconds(30));

// A carga roda em segundo plano, a não ser que seja desligada (testes chamam o EltJob direto).
if (builder.Configuration.GetValue("Elt:Enabled", true))
{
    builder.Services.AddHostedService<EltWorker>();
}

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    // Só em desenvolvimento: cria/atualiza o banco local ao subir.
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AnalyticsDbContext>().Database.MigrateAsync();
}

app.MapDashboard();
app.MapHealthEndpoints();

await app.RunAsync();

// Visível para os testes (WebApplicationFactory).
public partial class Program;
