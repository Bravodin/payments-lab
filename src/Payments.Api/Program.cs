using System.Text.Json.Serialization;
using Payments.Api.Features.Payments;
using Payments.Api.Features.Payments.Reconciliation;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

// Status como texto no JSON ("Paid"), e não como número.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Singleton: o armazenamento em memória precisa ser o mesmo para todas as requisições.
builder.Services.AddSingleton<IPaymentStore, InMemoryPaymentStore>();
builder.Services.AddSingleton<IPaymentProvider, FakePaymentProvider>();
builder.Services.AddScoped<CreatePaymentHandler>();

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

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.MapPayments();

app.Run();
