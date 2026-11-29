namespace Payments.Api.Features.Payments;

public interface IPaymentProvider
{
    // true = cobrado, false = recusado.
    // Exceção ou timeout = resultado desconhecido (o pagamento vai para Unknown).
    Task<bool> ChargeAsync(Payment payment, CancellationToken cancellationToken);
}
