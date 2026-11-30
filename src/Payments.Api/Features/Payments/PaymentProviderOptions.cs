using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Payments.Api.Features.Payments;

// Configuração do provedor de pagamento.
// Origem da ApiKey: Key Vault no Azure (segredo PaymentProvider--ApiKey),
// dotnet user-secrets localmente. Nunca em appsettings nem no código.
public sealed class PaymentProviderOptions
{
    public const string SectionName = "PaymentProvider";

    public string? ApiKey { get; set; }
}

// Diz se a chave do provedor foi carregada, sem nunca expor o valor.
// Sem chave: Degraded (a API sobe, mas o problema aparece em /health/ready).
public sealed class PaymentProviderConfigHealthCheck(IOptions<PaymentProviderOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.IsNullOrWhiteSpace(options.Value.ApiKey)
            ? HealthCheckResult.Degraded("Chave do provedor de pagamento não configurada.")
            : HealthCheckResult.Healthy("Chave do provedor de pagamento carregada."));
}
