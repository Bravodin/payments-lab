using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Sales.Api;

// Probes do Kubernetes:
// - /health/live:  o processo está de pé (não verifica dependências)
// - /health/ready: pode receber tráfego (verifica o banco Sales, quando configurado)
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
