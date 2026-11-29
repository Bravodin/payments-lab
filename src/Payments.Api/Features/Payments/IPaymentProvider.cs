namespace Payments.Api.Features.Payments;

public interface IPaymentProvider
{
    // true = cobrado, false = recusado.
    // Exceção ou timeout = resultado desconhecido (o pagamento vai para Unknown).
    // O payment.Id é a referência da cobrança no provedor.
    Task<bool> ChargeAsync(Payment payment, CancellationToken cancellationToken);

    // Consulta o resultado de uma cobrança já enviada. Usado pela reconciliação.
    Task<ProviderChargeStatus> GetStatusAsync(Guid paymentId, CancellationToken cancellationToken);
}

public enum ProviderChargeStatus
{
    Pending = 1,    // o provedor recebeu, mas ainda não decidiu
    Paid = 2,
    Failed = 3,
    NotFound = 4    // o provedor não conhece a cobrança
}
