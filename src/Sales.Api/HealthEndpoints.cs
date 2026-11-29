using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Sales.Api;

// Probes do Kubernetes. A Sales ainda não tem dependências: ready = live.
// Quando ganhar banco (work item 48), o check entra com a tag "ready".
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
