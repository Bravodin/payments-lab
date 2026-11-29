using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Payments.Api.Health;

// Probes do Kubernetes:
// - /health/live:  o processo está de pé (não verifica dependências; se falhar, o pod é reiniciado)
// - /health/ready: pode receber tráfego (verifica o banco; se falhar, o pod sai do balanceamento)
public static class HealthEndpoints
{
    public const string ReadyTag = "ready";

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadyTag) });
        return app;
    }
}
