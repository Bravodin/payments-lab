namespace Payments.Api.Features.Payments;

// Simulador até existir a integração com um provedor real: aprova tudo.
public sealed class FakePaymentProvider : IPaymentProvider
{
    public async Task<bool> ChargeAsync(Payment payment, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        return true;
    }
}
