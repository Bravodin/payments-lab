using System.Globalization;
using System.Threading.RateLimiting;

namespace Analytics.Api;

// Limite de requisições contra abuso (rajadas, scripts martelando a API).
// O APIM no plano Consumption não tem rate-limit-by-key, então ele só informa o IP real do
// cliente no cabeçalho X-Client-IP (edge.bicep) e o limite é aplicado aqui, em duas camadas:
// - por cliente: RateLimit:PerClientPerMinute (padrão 120/min);
// - global, por réplica: RateLimit:GlobalPerMinute (padrão 1200/min), que segura quem
//   falsificar o cabeçalho chamando o ingress direto.
// /health fica de fora (probes do Kubernetes e testes de fumaça).
public static class ClientRateLimit
{
    public const string ClientIpHeader = "X-Client-IP";
    public const string SectionName = "RateLimit";

    public static IServiceCollection AddClientRateLimit(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var perClient = Math.Max(1, section.GetValue("PerClientPerMinute", 120));
        var global = Math.Max(perClient, section.GetValue("GlobalPerMinute", 1200));

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }
                return ValueTask.CompletedTask;
            };
            limiter.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(http => IsExempt(http)
                    ? RateLimitPartition.GetNoLimiter("exempt")
                    : RateLimitPartition.GetFixedWindowLimiter(ClientKey(http), _ => PerMinute(perClient))),
                PartitionedRateLimiter.Create<HttpContext, string>(http => IsExempt(http)
                    ? RateLimitPartition.GetNoLimiter("exempt")
                    : RateLimitPartition.GetFixedWindowLimiter("all", _ => PerMinute(global))));
        });
        return services;
    }

    private static bool IsExempt(HttpContext http) => http.Request.Path.StartsWithSegments("/health");

    private static string ClientKey(HttpContext http)
    {
        var header = http.Request.Headers[ClientIpHeader].ToString();
        return string.IsNullOrWhiteSpace(header)
            ? http.Connection.RemoteIpAddress?.ToString() ?? "unknown"
            : header.Trim();
    }

    private static FixedWindowRateLimiterOptions PerMinute(int permits) => new()
    {
        PermitLimit = permits,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
    };
}
