namespace Payments.Api.Features.Payments.Reconciliation;

public sealed class ReconciliationOptions
{
    public const string SectionName = "Reconciliation";

    // De quanto em quanto tempo o worker roda.
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    // Tempo sem mudança de estado para um pagamento ser reconciliado.
    // Tem que ser bem maior que o timeout da cobrança (10 s), para não
    // disputar o pagamento com uma requisição que ainda está em andamento.
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromMinutes(5);

    // A partir da criação: depois disso, NotFound no provedor vira Failed.
    public TimeSpan NotFoundFailAfter { get; set; } = TimeSpan.FromHours(24);

    // Timeout de cada consulta ao provedor.
    public TimeSpan ProviderTimeout { get; set; } = TimeSpan.FromSeconds(10);
}
