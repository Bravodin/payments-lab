namespace Analytics.Api.Features.Dashboard;

// Valor do período atual e do período anterior de mesmo tamanho (para a variação).
public sealed record Metric(decimal? Current, decimal? Previous);

public sealed record DashboardPeriod(DateTimeOffset From, DateTimeOffset To, DateTimeOffset PreviousFrom, int Days);

public sealed record DashboardKpis(
    Metric Tpv,
    Metric Orders,
    Metric PaidOrders,
    Metric Conversion,
    Metric Approval,
    Metric AverageTicket,
    Metric Customers,
    Metric CancelRate,
    Metric TimeToPayP50Seconds,
    Metric TimeToPayP95Seconds,
    Metric UnknownSeen,
    Metric UnknownResolved);

public sealed record DailyPoint(DateOnly Date, long Orders, long PaidOrders, decimal Tpv, decimal? Approval);

public sealed record StatusCount(string Status, long Orders);

public sealed record Funnel(long Created, long PaymentRequested, long Paid);

public sealed record ProductSales(string Sku, long Units, decimal Revenue);

public sealed record WeekdayAverage(int DayOfWeek, decimal AverageOrders, decimal AverageTpv);

public sealed record SourceFreshness(
    string Source,
    DateTimeOffset? LastSuccessAt,
    long? LagSeconds,
    int? RowsRead,
    long? SourceRowCount,
    long WarehouseRowCount);

public sealed record QualityCheck(string Id, bool Ok, long Value);

public sealed record DataQuality(
    IReadOnlyList<SourceFreshness> Sources,
    int FailedRuns24h,
    long SyntheticOrders,
    IReadOnlyList<QualityCheck> Checks);

public sealed record DashboardResponse(
    DashboardPeriod Period,
    bool IncludeSynthetic,
    DashboardKpis Kpis,
    IReadOnlyList<DailyPoint> Daily,
    IReadOnlyList<StatusCount> Statuses,
    Funnel Funnel,
    IReadOnlyList<ProductSales> TopProducts,
    IReadOnlyList<WeekdayAverage> Weekdays,
    DataQuality Quality);
