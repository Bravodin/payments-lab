using System.Text.Json.Serialization;
using Payments.Api.Features.Payments;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

// Status como texto no JSON ("Paid"), e não como número.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Singleton: o armazenamento em memória precisa ser o mesmo para todas as requisições.
builder.Services.AddSingleton<IPaymentStore, InMemoryPaymentStore>();
builder.Services.AddSingleton<IPaymentProvider, FakePaymentProvider>();
builder.Services.AddScoped<CreatePaymentHandler>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.MapPayments();

app.Run();
