using Microsoft.AspNetCore.Mvc;

namespace Sales.Api.Features.Orders;

public sealed record OrderItemResponse(string Sku, int Quantity, decimal UnitPrice, decimal LineTotal);

public sealed record OrderResponse(
    Guid Id,
    Guid CustomerId,
    IReadOnlyList<OrderItemResponse> Items,
    decimal Total,
    string Currency,
    OrderStatus Status,
    DateTimeOffset CreatedAt)
{
    public static OrderResponse From(Order order) => new(
        order.Id,
        order.CustomerId,
        [.. order.Items.Select(i => new OrderItemResponse(i.Sku, i.Quantity, i.UnitPrice, i.LineTotal))],
        order.Total,
        order.Currency,
        order.Status,
        order.CreatedAt);
}

public static class OrderEndpoints
{
    public static IEndpointRouteBuilder MapOrders(this IEndpointRouteBuilder app)
    {
        app.MapPost("/orders", CreateAsync);
        app.MapGet("/orders/{id:guid}", GetByIdAsync);
        return app;
    }

    private static async Task<IResult> CreateAsync(
        CreateOrderRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CreateOrderHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(idempotencyKey, request, cancellationToken);
        Telemetry.TagIdempotency(idempotencyKey, Outcome(result.Outcome), result.Order?.Id);

        return result.Outcome switch
        {
            CreateOrderOutcome.MissingKey or CreateOrderOutcome.InvalidRequest =>
                Results.Problem(result.Error, statusCode: StatusCodes.Status400BadRequest),

            CreateOrderOutcome.TotalMismatch or CreateOrderOutcome.KeyReusedWithOtherBody =>
                Results.Problem(result.Error, statusCode: StatusCodes.Status422UnprocessableEntity),

            CreateOrderOutcome.Created =>
                Results.Created($"/orders/{result.Order!.Id}", OrderResponse.From(result.Order)),

            _ => Results.Ok(OrderResponse.From(result.Order!))
        };
    }

    private static string Outcome(CreateOrderOutcome outcome) => outcome switch
    {
        CreateOrderOutcome.Created => "created",
        CreateOrderOutcome.Replayed => "replayed",
        CreateOrderOutcome.KeyReusedWithOtherBody => "key-reused",
        _ => "rejected"
    };

    private static async Task<IResult> GetByIdAsync(Guid id, IOrderStore store, CancellationToken cancellationToken) =>
        await store.FindByIdAsync(id, cancellationToken) is { } order
            ? Results.Ok(OrderResponse.From(order))
            : Results.NotFound();
}
