using Microsoft.AspNetCore.Mvc;

namespace Payments.Api.Features.Payments;

public sealed record PaymentResponse(Guid Id, Guid OrderId, decimal Amount, string Currency, PaymentStatus Status)
{
    public static PaymentResponse From(Payment payment) =>
        new(payment.Id, payment.OrderId, payment.Amount, payment.Currency, payment.Status);
}

public static class PaymentEndpoints
{
    public static IEndpointRouteBuilder MapPayments(this IEndpointRouteBuilder app)
    {
        app.MapPost("/payments", CreateAsync);
        app.MapGet("/payments/{id:guid}", GetByIdAsync).WithName("GetPaymentById");
        return app;
    }

    private static async Task<IResult> CreateAsync(
        CreatePaymentRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CreatePaymentHandler handler)
    {
        var result = await handler.HandleAsync(idempotencyKey, request);
        Telemetry.TagIdempotency(idempotencyKey, Outcome(result.Outcome), result.Payment?.OrderId, result.Payment?.Id);

        return result.Outcome switch
        {
            CreatePaymentOutcome.MissingKey or CreatePaymentOutcome.InvalidRequest =>
                Results.Problem(result.Error, statusCode: StatusCodes.Status400BadRequest),

            CreatePaymentOutcome.KeyReusedWithOtherBody =>
                Results.Problem(result.Error, statusCode: StatusCodes.Status422UnprocessableEntity),

            // Ainda sem resultado final (Pending, Processing ou Unknown): 202.
            _ when !IsFinal(result.Payment!.Status) =>
                Results.Accepted(Location(result.Payment), PaymentResponse.From(result.Payment)),

            CreatePaymentOutcome.Created =>
                Results.Created(Location(result.Payment), PaymentResponse.From(result.Payment)),

            _ => Results.Ok(PaymentResponse.From(result.Payment))
        };
    }

    private static string Outcome(CreatePaymentOutcome outcome) => outcome switch
    {
        CreatePaymentOutcome.Created => "created",
        CreatePaymentOutcome.Replayed => "replayed",
        CreatePaymentOutcome.KeyReusedWithOtherBody => "key-reused",
        _ => "rejected"
    };

    private static async Task<IResult> GetByIdAsync(Guid id, IPaymentStore store) =>
        await store.FindByIdAsync(id) is { } payment
            ? Results.Ok(PaymentResponse.From(payment))
            : Results.NotFound();

    private static bool IsFinal(PaymentStatus status) => status is PaymentStatus.Paid or PaymentStatus.Failed;

    private static string Location(Payment payment) => $"/payments/{payment.Id}";
}
