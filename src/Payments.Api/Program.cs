using System.Text.Json.Serialization;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.EntityFrameworkCore;
using Payments.Api;
using Payments.Api.Features.Payments;
using Payments.Api.Features.Payments.Persistence;
using Payments.Api.Features.Payments.Reconciliation;
using Payments.Api.Health;
using Payments.Api.Messaging;

var builder = WebApplication.CreateBuilder(args);

// OpenTelemetry -> Application Insights (só se APPLICATIONINSIGHTS_CONNECTION_STRING estiver configurada).
builder.AddTelemetry();

// Segredos do Key Vault viram configuração: PaymentProvider--ApiKey -> PaymentProvider:ApiKey.
// Só quando KeyVault:Uri está configurado (no AKS); a identidade é a do Workload Identity.
// Se o cofre estiver inacessível, a API não sobe: o rollout falha e a versão anterior fica.
var keyVaultUri = builder.Configuration["KeyVault:Uri"];
if (!string.IsNullOrWhiteSpace(keyVaultUri))
{
    builder.Configuration.AddAzureKeyVault(new Uri(keyVaultUri), new DefaultAzureCredential());
}

builder.Services.AddOpenApi();

// Status como texto no JSON ("Paid"), e não como número.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var healthChecks = builder.Services.AddHealthChecks();

builder.Services.AddOptions<PaymentProviderOptions>()
    .Bind(builder.Configuration.GetSection(PaymentProviderOptions.SectionName));
healthChecks.AddCheck<PaymentProviderConfigHealthCheck>("payment-provider-config", tags: [HealthEndpoints.ReadyTag]);

// Com connection string: SQL Server (local no Docker, Azure SQL na nuvem).
// Sem ela: armazenamento em memória, usado nos testes que não precisam de banco.
var connectionString = builder.Configuration.GetConnectionString("Payments");
if (connectionString is not null)
{
    builder.Services.AddDbContext<PaymentsDbContext>(options =>
        options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));
    builder.Services.AddScoped<IPaymentStore, SqlPaymentStore>();
    builder.Services.AddScoped<IOutboxStore, SqlOutboxStore>();
    healthChecks.AddDbContextCheck<PaymentsDbContext>("sql", tags: [HealthEndpoints.ReadyTag]);
}
else
{
    // Singleton: o armazenamento em memória precisa ser o mesmo para todas as requisições.
    builder.Services.AddSingleton<InMemoryOutboxStore>();
    builder.Services.AddSingleton<IOutboxStore>(sp => sp.GetRequiredService<InMemoryOutboxStore>());
    builder.Services.AddSingleton<IPaymentStore, InMemoryPaymentStore>();
}

builder.Services.AddSingleton<IPaymentProvider, FakePaymentProvider>();
builder.Services.AddScoped<CreatePaymentHandler>();

// Limite de requisições por cliente (ver ClientRateLimit).
builder.Services.AddClientRateLimit(builder.Configuration);

// Service Bus: consome payment-requests (da Sales) e publica o outbox em payment-results.
// - Local: connection string do emulador (ConnectionStrings:ServiceBus).
// - Azure: namespace + Workload Identity (ServiceBus:FullyQualifiedNamespace), sem chave.
// Sem nenhum dos dois, a API atende só por HTTP e os resultados ficam pendentes no outbox.
builder.Services.AddOptions<OutboxOptions>().Bind(builder.Configuration.GetSection(OutboxOptions.SectionName));
var serviceBusConnectionString = builder.Configuration.GetConnectionString("ServiceBus");
var serviceBusNamespace = builder.Configuration["ServiceBus:FullyQualifiedNamespace"];
var messagingEnabled = serviceBusConnectionString is not null || serviceBusNamespace is not null;
if (messagingEnabled)
{
    builder.Services.AddSingleton(_ => serviceBusConnectionString is not null
        ? new ServiceBusClient(serviceBusConnectionString)
        : new ServiceBusClient(serviceBusNamespace, new DefaultAzureCredential()));
    builder.Services.AddSingleton<IMessagePublisher, ServiceBusMessagePublisher>();
    builder.Services.AddScoped<OutboxProcessor>();
    builder.Services.AddHostedService<OutboxPublisherWorker>();

    builder.Services.AddScoped<PaymentRequestedHandler>();
    builder.Services.AddHostedService(sp => new ServiceBusConsumerWorker<PaymentRequestedHandler>(
        sp.GetRequiredService<ServiceBusClient>(),
        sp.GetRequiredService<IServiceScopeFactory>(),
        PaymentRequested.Queue,
        sp.GetRequiredService<ILogger<ServiceBusConsumerWorker<PaymentRequestedHandler>>>()));
}

// Relógio injetado: nos testes, dá para trocar por um relógio controlado.
builder.Services.AddSingleton(TimeProvider.System);

// Reconciliação de pagamentos em Processing/Unknown.
builder.Services.AddOptions<ReconciliationOptions>()
    .Bind(builder.Configuration.GetSection(ReconciliationOptions.SectionName))
    .Validate(o => o.Interval > TimeSpan.Zero && o.ProviderTimeout > TimeSpan.Zero,
        "Interval e ProviderTimeout devem ser maiores que zero.")
    .Validate(o => o.StaleAfter >= TimeSpan.FromMinutes(1),
        "StaleAfter deve ser de pelo menos 1 minuto, bem acima do timeout da cobrança.")
    .Validate(o => o.NotFoundFailAfter > o.StaleAfter,
        "NotFoundFailAfter deve ser maior que StaleAfter.")
    .ValidateOnStart();
builder.Services.AddScoped<PaymentReconciler>();
builder.Services.AddHostedService<ReconciliationWorker>();

var app = builder.Build();

if (connectionString is null)
{
#pragma warning disable CA1848 // Mensagem única na partida: não compensa um LoggerMessage.
    app.Logger.LogWarning(
        "ConnectionStrings:Payments não configurada: usando armazenamento EM MEMÓRIA (dados somem ao reiniciar). " +
        "Para usar o SQL Server local, configure o dotnet user-secrets (veja o README).");
#pragma warning restore CA1848
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    // Só em desenvolvimento: cria/atualiza o banco local ao subir.
    // Em Azure, as migrations rodam no pipeline, antes do deploy.
    if (connectionString is not null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Database.MigrateAsync();
    }
}

// No cluster o TLS termina no ingress; o redirecionamento só faz sentido rodando local.
if (app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseRateLimiter();
app.MapPayments();
app.MapHealthEndpoints();

await app.RunAsync();
