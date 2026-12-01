using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using OpenTelemetry.Resources;

namespace Analytics.Api;

public static class Telemetry
{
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

        builder.Services.AddOpenTelemetry()
            .UseAzureMonitor(options =>
            {
                options.ConnectionString = connectionString;
                options.Credential = new DefaultAzureCredential();
            })
            .ConfigureResource(resource => resource.AddService(serviceName: "analytics-api"));
    }
}
