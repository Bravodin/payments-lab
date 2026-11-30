using System.Diagnostics;
using System.Diagnostics.Metrics;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using OpenTelemetry.Resources;

namespace Sales.Api;

// Traces e métricas próprias da API, enviados ao Application Insights pelo OpenTelemetry.
public static class Telemetry
{
    public const string Name = "Sales.Api";

    public static readonly ActivitySource ActivitySource = new(Name);

    private static readonly Meter Meter = new(Name);

    public static readonly Counter<long> OutboxPublished =
        Meter.CreateCounter<long>("messaging.outbox.published", description: "Mensagens do outbox publicadas.");

    public static readonly Counter<long> OutboxPublishFailures =
        Meter.CreateCounter<long>("messaging.outbox.publish_failures", description: "Falhas ao publicar mensagens do outbox.");

    public static readonly Counter<long> DeadLettered =
        Meter.CreateCounter<long>("messaging.dead_lettered", description: "Mensagens enviadas para a dead-letter.");

    public static readonly Counter<long> OrderStatusChanges =
        Meter.CreateCounter<long>("orders.status_changes", description: "Pedidos que chegaram a um status (tag status).");
    // Marca a operação atual (requisição HTTP ou mensagem) com os dados de idempotência.
    // Vira colunas no Application Insights (Properties): dá para provar, por chave, que
    // várias tentativas resultaram num único pedido/pagamento. Payloads não são gravados.
    public static void TagIdempotency(string? key, string outcome, Guid? orderId = null, Guid? paymentId = null)
    {
        var activity = Activity.Current;
        if (activity is null)
        {
            return;
        }

        activity.SetTag("idempotency.key", key);
        activity.SetTag("idempotency.outcome", outcome);
        if (orderId is { } order)
        {
            activity.SetTag("order.id", order.ToString());
        }

        if (paymentId is { } payment)
        {
            activity.SetTag("payment.id", payment.ToString());
        }
    }

    // Liga o OpenTelemetry só se houver Application Insights configurado.
    // Autenticação pelo Microsoft Entra (Workload Identity no AKS, az login local): sem chave.
    public static void AddTelemetry(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var connectionString = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        // Traces do SDK do Service Bus (envio/recebimento) e propagação do contexto nas mensagens.
        AppContext.SetSwitch("Azure.Experimental.EnableActivitySource", true);

        builder.Services.AddOpenTelemetry()
            .UseAzureMonitor(options =>
            {
                options.ConnectionString = connectionString;
                options.Credential = new DefaultAzureCredential();
            })
            .ConfigureResource(resource => resource.AddService(serviceName: "sales-api"))
            .WithTracing(tracing => tracing.AddSource(Name, "Azure.Messaging.ServiceBus.*"))
            .WithMetrics(metrics => metrics.AddMeter(Name));
    }
}
