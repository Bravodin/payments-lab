using System.Collections.Concurrent;
using Payments.Api.Messaging;

namespace Payments.Api.Features.Payments;

public interface IPaymentStore
{
    // Operação atômica: grava o pagamento novo ou devolve o que já usa a mesma
    // Idempotency-Key. Created = true só para quem gravou primeiro.
    Task<(Payment Payment, bool Created)> GetOrAddAsync(Payment payment, CancellationToken cancellationToken = default);

    // Salva a mudança de estado e, se houver, a mensagem do outbox na MESMA transação.
    Task UpdateAsync(Payment payment, OutboxMessage? message = null, CancellationToken cancellationToken = default);

    Task<Payment?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);

    // Pagamentos em Processing ou Unknown sem mudança de estado desde updatedBefore.
    Task<IReadOnlyList<Payment>> ListStaleAsync(DateTimeOffset updatedBefore, CancellationToken cancellationToken = default);
}

// Provisório: a garantia vale só dentro de um processo. Com mais de um pod,
// ela tem que vir de um índice único em IdempotencyKey no banco.
public sealed class InMemoryPaymentStore(InMemoryOutboxStore? outbox = null) : IPaymentStore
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
    public Task UpdateAsync(Payment payment, OutboxMessage? message = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payment);

        if (!_byId.ContainsKey(payment.Id))
        {
            throw new InvalidOperationException($"Pagamento {payment.Id} não existe.");
        }

        if (message is not null)
        {
            outbox?.Add(message);
        }

        return Task.CompletedTask;
    }

    public Task<Payment?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_byId.GetValueOrDefault(id));

    public Task<IReadOnlyList<Payment>> ListStaleAsync(DateTimeOffset updatedBefore, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Payment> stale = _byId.Values
            .Where(p => p.Status is PaymentStatus.Processing or PaymentStatus.Unknown && p.UpdatedAt < updatedBefore)
            .ToList();

        return Task.FromResult(stale);
    }
}
