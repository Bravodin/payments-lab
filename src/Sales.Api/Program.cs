using System.Text.Json.Serialization;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.EntityFrameworkCore;
using Sales.Api;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Orders.Outbox;
using Sales.Api.Features.Orders.Persistence;

var builder = WebApplication.CreateBuilder(args);

// OpenTelemetry -> Application Insights (só se APPLICATIONINSIGHTS_CONNECTION_STRING estiver configurada).
builder.AddTelemetry();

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
    builder.Services.AddScoped<IOutboxStore, SqlOutboxStore>();
    healthChecks.AddDbContextCheck<SalesDbContext>("sql", tags: [HealthEndpoints.ReadyTag]);
}
else
{
    builder.Services.AddSingleton<InMemoryOutboxStore>();
    builder.Services.AddSingleton<IOutboxStore>(sp => sp.GetRequiredService<InMemoryOutboxStore>());
    builder.Services.AddSingleton<IOrderStore, InMemoryOrderStore>();
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<CreateOrderHandler>();

// Limite de requisições por cliente (ver ClientRateLimit).
builder.Services.AddClientRateLimit(builder.Configuration);

// Outbox -> Service Bus.
// - Local: connection string do emulador (ConnectionStrings:ServiceBus).
// - Azure: namespace + Workload Identity (ServiceBus:FullyQualifiedNamespace), sem chave.
// Sem nenhum dos dois, o publicador não sobe e as mensagens ficam pendentes no outbox.
builder.Services.AddOptions<OutboxOptions>().Bind(builder.Configuration.GetSection(OutboxOptions.SectionName));
var serviceBusConnectionString = builder.Configuration.GetConnectionString("ServiceBus");
var serviceBusNamespace = builder.Configuration["ServiceBus:FullyQualifiedNamespace"];
var publisherEnabled = serviceBusConnectionString is not null || serviceBusNamespace is not null;
if (publisherEnabled)
{
    builder.Services.AddSingleton(_ => serviceBusConnectionString is not null
        ? new ServiceBusClient(serviceBusConnectionString)
        : new ServiceBusClient(serviceBusNamespace, new DefaultAzureCredential()));
    builder.Services.AddSingleton<IMessagePublisher, ServiceBusMessagePublisher>();
    builder.Services.AddScoped<OutboxProcessor>();
    builder.Services.AddHostedService<OutboxPublisherWorker>();

    // Resultado dos pagamentos (fila payment-results, publicada pela Payments).
    builder.Services.AddScoped<PaymentResultHandler>();
    builder.Services.AddHostedService(sp => new ServiceBusConsumerWorker<PaymentResultHandler>(
        sp.GetRequiredService<ServiceBusClient>(),
        sp.GetRequiredService<IServiceScopeFactory>(),
        PaymentResult.Queue,
        sp.GetRequiredService<ILogger<ServiceBusConsumerWorker<PaymentResultHandler>>>()));
}

var app = builder.Build();

#pragma warning disable CA1848 // Mensagens únicas na partida: não compensa um LoggerMessage.
if (connectionString is null)
{
    app.Logger.LogWarning(
        "ConnectionStrings:Sales não configurada: usando armazenamento EM MEMÓRIA (dados somem ao reiniciar). " +
        "Para usar o SQL Server local, configure o dotnet user-secrets (veja o README).");
}

if (!publisherEnabled)
{
    app.Logger.LogWarning(
        "Service Bus não configurado: os pedidos de pagamento ficam pendentes no outbox até ele ser configurado.");
}
#pragma warning restore CA1848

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

app.UseRateLimiter();
app.MapOrders();
app.MapHealthEndpoints();

await app.RunAsync();
