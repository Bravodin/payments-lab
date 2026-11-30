using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Orders.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

// Status como texto no JSON ("PendingPayment"), e não como número.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var healthChecks = builder.Services.AddHealthChecks();

// Com connection string: SQL Server (banco "Sales", próprio da Sales).
// Sem ela: armazenamento em memória, usado nos testes que não precisam de banco.
var connectionString = builder.Configuration.GetConnectionString("Sales");
if (connectionString is not null)
{
    builder.Services.AddDbContext<SalesDbContext>(options =>
        options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));
    builder.Services.AddScoped<IOrderStore, SqlOrderStore>();
    healthChecks.AddDbContextCheck<SalesDbContext>("sql", tags: [HealthEndpoints.ReadyTag]);
}
else
{
    builder.Services.AddSingleton<IOrderStore, InMemoryOrderStore>();
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<CreateOrderHandler>();

var app = builder.Build();

if (connectionString is null)
{
#pragma warning disable CA1848 // Mensagem única na partida: não compensa um LoggerMessage.
    app.Logger.LogWarning(
        "ConnectionStrings:Sales não configurada: usando armazenamento EM MEMÓRIA (dados somem ao reiniciar). " +
        "Para usar o SQL Server local, configure o dotnet user-secrets (veja o README).");
#pragma warning restore CA1848
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    // Só em desenvolvimento: cria/atualiza o banco local ao subir.
    if (connectionString is not null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SalesDbContext>().Database.MigrateAsync();
    }

    // No cluster o TLS termina no ingress; o redirecionamento só faz sentido rodando local.
    app.UseHttpsRedirection();
}

app.MapOrders();
app.MapHealthEndpoints();

await app.RunAsync();
