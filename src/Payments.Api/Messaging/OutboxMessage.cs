using System.Diagnostics;

namespace Payments.Api.Messaging;

// Mensagem a publicar, gravada na MESMA transação da mudança de estado do pagamento.
// Assim nunca existe pagamento finalizado sem aviso, nem aviso sem pagamento.
public sealed class OutboxMessage
{
    public OutboxMessage(Guid id, string type, string destination, string payload, DateTimeOffset createdAt)
    {
        Id = id;
        Type = type;
        Destination = destination;
        Payload = payload;
        CreatedAt = createdAt;
        // Contexto do trace de quem gerou a mensagem: o publicador continua o mesmo trace.
        TraceParent = Activity.Current?.Id;
    }

    private OutboxMessage() { } // Para ORM

    // Também é o MessageId no Service Bus: um reenvio usa o mesmo id.
    public Guid Id { get; private set; }

    public string Type { get; private set; } = string.Empty;

    // Fila ou tópico de destino.
    public string Destination { get; private set; } = string.Empty;

    // Corpo em JSON.
    public string Payload { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ProcessedAt { get; private set; }

    // Reserva de um publicador (e espera antes de nova tentativa, após falha).
    public DateTimeOffset? LockedUntil { get; private set; }

    public int Attempts { get; private set; }

    public string? LastError { get; private set; }

    // W3C traceparent (00-<trace>-<span>-<flags>), para o trace atravessar o outbox.
    public string? TraceParent { get; private set; }

    public void MarkPublished(DateTimeOffset at)
    {
        ProcessedAt = at;
        LockedUntil = null;
        LastError = null;
    }

    public void MarkFailed(string reason, DateTimeOffset retryAt)
    {
        Attempts++;
        LastError = reason.Length > 1000 ? reason[..1000] : reason;
        LockedUntil = retryAt;
    }

    public void Lock(DateTimeOffset until) => LockedUntil = until;
}
