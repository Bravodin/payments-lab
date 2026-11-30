using Payments.Api.Messaging;

namespace Payments.Api.Features.Payments;

public enum CreatePaymentOutcome
{
    Created,            // pagamento novo, processado nesta requisição
    Replayed,           // mesma chave e mesmo corpo: devolve o existente
    MissingKey,         // sem Idempotency-Key
    InvalidRequest,     // corpo inválido
    KeyReusedWithOtherBody
}

public sealed record CreatePaymentResult(CreatePaymentOutcome Outcome, Payment? Payment = null, string? Error = null);

public sealed class CreatePaymentHandler(IPaymentStore store, IPaymentProvider provider, TimeProvider time)
{
    private const int MaxKeyLength = 100;
    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(10);

    public async Task<CreatePaymentResult> HandleAsync(string? idempotencyKey, CreatePaymentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 1. Valida a chave e o corpo.
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > MaxKeyLength)
        {
            return new(CreatePaymentOutcome.MissingKey, Error: $"O cabeçalho Idempotency-Key é obrigatório (até {MaxKeyLength} caracteres).");
        }

        if (Validate(request) is { } error)
        {
            return new(CreatePaymentOutcome.InvalidRequest, Error: error);
        }

        // 2. Cria como Pending e tenta gravar. Se a chave já existe, não cobra de novo.
        var (payment, created) = await store.GetOrAddAsync(new Payment(Guid.NewGuid(), idempotencyKey, request, time.GetUtcNow()));

        if (!created)
        {
            return payment.IsSameRequest(request)
                ? new(CreatePaymentOutcome.Replayed, payment)
                : new(CreatePaymentOutcome.KeyReusedWithOtherBody, Error: "Idempotency-Key já usada com outro conteúdo.");
        }

        // 3. Marca como Processing e salva ANTES de chamar o provedor.
        payment.MarkProcessing(time.GetUtcNow());
        await store.UpdateAsync(payment);

        // 4. Chama o provedor e aplica o resultado.
        switch (await ChargeAsync(payment))
        {
            case true:
                payment.MarkPaid(time.GetUtcNow());
                break;
            case false:
                payment.MarkFailed(time.GetUtcNow());
                break;
            case null:
                payment.MarkUnknown(time.GetUtcNow());
                break;
        }

        // 5. Salva o estado final. Paid/Failed: o resultado vai para o outbox na mesma
        //    transação (a Sales fica sabendo). Unknown: só a reconciliação decide depois.
        await store.UpdateAsync(payment, ResultMessage(payment));
        Telemetry.PaymentStatusChanges.Add(1, new KeyValuePair<string, object?>("status", payment.Status.ToString()));
        return new(CreatePaymentOutcome.Created, payment);
    }

    private OutboxMessage? ResultMessage(Payment payment) =>
        payment.Status is PaymentStatus.Paid or PaymentStatus.Failed
            ? PaymentResult.ToOutbox(payment, time.GetUtcNow())
            : null;

    // null = resultado desconhecido (timeout ou erro): o provedor pode ter cobrado.
    private async Task<bool?> ChargeAsync(Payment payment)
    {
        // Não usa o token da requisição: se o cliente desconectar, a cobrança
        // já pode estar em andamento e não deve ser abandonada no meio.
        using var timeout = new CancellationTokenSource(ProviderTimeout);
        try
        {
            return await provider.ChargeAsync(payment, timeout.Token);
        }
#pragma warning disable CA1031 // Qualquer falha do provedor deixa o resultado desconhecido.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    private static string? Validate(CreatePaymentRequest request)
    {
        if (request.OrderId == Guid.Empty)
        {
            return "orderId é obrigatório.";
        }

        if (request.Amount <= 0)
        {
            return "amount deve ser maior que zero.";
        }

        if (request.Currency is not { Length: 3 } || !request.Currency.All(char.IsAsciiLetterUpper))
        {
            return "currency deve ter 3 letras maiúsculas (ex.: BRL).";
        }

        return null;
    }
}
