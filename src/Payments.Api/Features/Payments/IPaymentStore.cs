using System.Collections.Concurrent;

namespace Payments.Api.Features.Payments;

public interface IPaymentStore
{
    // Operação atômica: grava o pagamento novo ou devolve o que já usa a mesma
    // Idempotency-Key. Created = true só para quem gravou primeiro.
    Task<(Payment Payment, bool Created)> GetOrAddAsync(Payment payment, CancellationToken cancellationToken = default);

    Task UpdateAsync(Payment payment, CancellationToken cancellationToken = default);

    Task<Payment?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);
}

// Provisório: a garantia vale só dentro de um processo. Com mais de um pod,
// ela tem que vir de um índice único em IdempotencyKey no banco.
public sealed class InMemoryPaymentStore : IPaymentStore
{
    private readonly ConcurrentDictionary<string, Payment> _byKey = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, Payment> _byId = new();

    public Task<(Payment Payment, bool Created)> GetOrAddAsync(Payment payment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payment);

        var stored = _byKey.GetOrAdd(payment.IdempotencyKey, payment);
        var created = ReferenceEquals(stored, payment);

        if (created)
        {
            _byId[payment.Id] = payment;
        }

        return Task.FromResult((stored, created));
    }

    // Em memória o objeto já é o mesmo que está guardado, então não há o que copiar.
    // Existe para o handler já seguir o fluxo de um banco real (salvar após cada mudança).
    public Task UpdateAsync(Payment payment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payment);

        if (!_byId.ContainsKey(payment.Id))
        {
            throw new InvalidOperationException($"Pagamento {payment.Id} não existe.");
        }

        return Task.CompletedTask;
    }

    public Task<Payment?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_byId.GetValueOrDefault(id));
}
