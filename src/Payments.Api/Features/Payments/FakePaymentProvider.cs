using System.Collections.Concurrent;

namespace Payments.Api.Features.Payments;

// Simulador até existir a integração com um provedor real: aprova tudo
// e lembra das cobranças, para a reconciliação conseguir consultá-las.
public sealed class FakePaymentProvider : IPaymentProvider
{
    private readonly ConcurrentDictionary<Guid, ProviderChargeStatus> _charges = new();

    public async Task<bool> ChargeAsync(Payment payment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payment);

        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        _charges[payment.Id] = ProviderChargeStatus.Paid;
        return true;
    }

    public Task<ProviderChargeStatus> GetStatusAsync(Guid paymentId, CancellationToken cancellationToken) =>
        Task.FromResult(_charges.GetValueOrDefault(paymentId, ProviderChargeStatus.NotFound));
}
