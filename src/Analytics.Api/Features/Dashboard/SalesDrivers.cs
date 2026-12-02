namespace Analytics.Api.Features.Dashboard;

// "Por que as vendas subiram ou caíram?" (AB#66). Tudo aqui é calculado pelo banco e por este
// código; o agente analista só lê e explica. Nenhum número da resposta dele sai do modelo.

// Valor atual, anterior, diferença e diferença em % (null quando o anterior é zero).
public sealed record Change(decimal Current, decimal Previous, decimal Delta, decimal? DeltaPercent)
{
    public static Change Of(decimal current, decimal previous) => new(
        Math.Round(current, 2),
        Math.Round(previous, 2),
        Math.Round(current - previous, 2),
        previous == 0 ? null : Math.Round((current - previous) / previous * 100, 1));
}

// Taxa (0 a 1) atual, anterior e diferença em pontos percentuais.
public sealed record RateChange(decimal? Current, decimal? Previous, decimal? DeltaPoints)
{
    public static RateChange Of(decimal? current, decimal? previous) => new(
        current is null ? null : Math.Round(current.Value, 4),
        previous is null ? null : Math.Round(previous.Value, 4),
        current is null || previous is null ? null : Math.Round((current.Value - previous.Value) * 100, 2));
}

// TPV = pedidos criados × conversão × ticket médio. A variação do TPV se divide em três efeitos
// (decomposição encadeada, que soma exatamente a variação):
//   volume    = (pedidos atuais − anteriores) × conversão anterior × ticket anterior
//   conversão = pedidos atuais × (conversão atual − anterior) × ticket anterior
//   ticket    = pedidos pagos atuais × (ticket atual − anterior)
public sealed record TpvDecomposition(
    Change Orders,
    RateChange Conversion,
    Change AverageTicket,
    decimal? VolumeEffect,
    decimal? ConversionEffect,
    decimal? TicketEffect);

public sealed record ProductDriver(
    string Sku,
    Change Revenue,
    long UnitsCurrent,
    long UnitsPrevious,
    decimal? ShareOfTpvChangePercent);

public sealed record CustomerSegment(long CustomersCurrent, long CustomersPrevious, Change PaidOrders, Change Tpv);

// Novos: primeira compra paga no período. Recorrentes: já tinham compra paga antes dele.
public sealed record CustomerDrivers(CustomerSegment New, CustomerSegment Returning);

public sealed record SalesDriversResponse(
    DashboardPeriod Period,
    bool IncludeSynthetic,
    string Direction,
    Change Tpv,
    TpvDecomposition Decomposition,
    IReadOnlyList<ProductDriver> Products,
    CustomerDrivers Customers,
    IReadOnlyList<string> Notes);

public static class SalesDriversMath
{
    public readonly record struct PeriodTotals(long Orders, long PaidOrders, decimal Tpv);

    public static TpvDecomposition Decompose(PeriodTotals current, PeriodTotals previous)
    {
        decimal? Rate(PeriodTotals p) => p.Orders == 0 ? null : (decimal)p.PaidOrders / p.Orders;
        decimal Ticket(PeriodTotals p) => p.PaidOrders == 0 ? 0 : p.Tpv / p.PaidOrders;

        var orders = Change.Of(current.Orders, previous.Orders);
        var conversion = RateChange.Of(Rate(current), Rate(previous));
        var ticket = Change.Of(Ticket(current), Ticket(previous));

        // Sem pedidos pagos no período anterior não há base para dividir a variação.
        if (previous.Orders == 0 || previous.PaidOrders == 0)
        {
            return new TpvDecomposition(orders, conversion, ticket, null, null, null);
        }

        var previousTicket = previous.Tpv / previous.PaidOrders;
        var previousRate = (decimal)previous.PaidOrders / previous.Orders;
        var currentRate = current.Orders == 0 ? 0 : (decimal)current.PaidOrders / current.Orders;
        var volume = (current.Orders - previous.Orders) * previousRate * previousTicket;
        var conversionEffect = current.Orders * (currentRate - previousRate) * previousTicket;
        // O resto é o efeito do ticket; assim os três somam exatamente a variação do TPV.
        var volumeRounded = Math.Round(volume, 2);
        var conversionRounded = Math.Round(conversionEffect, 2);
        var ticketRounded = Math.Round(current.Tpv - previous.Tpv, 2) - volumeRounded - conversionRounded;
        return new TpvDecomposition(orders, conversion, ticket, volumeRounded, conversionRounded, ticketRounded);
    }

    public static string Direction(decimal delta) => delta switch
    {
        > 0 => "up",
        < 0 => "down",
        _ => "flat",
    };
}
