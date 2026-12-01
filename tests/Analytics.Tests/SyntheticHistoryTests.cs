using System.Data;
using Analytics.Api.Features.Elt;

namespace Analytics.Tests;

public sealed class SyntheticHistoryTests
{
    private static readonly DateOnly First = new(2026, 9, 2);
    private static readonly DateOnly Last = new(2026, 11, 30);
    private static readonly DateTimeOffset LoadedAt = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IsTheSameEveryTime()
    {
        var a = SyntheticHistory.Generate(First, Last, LoadedAt);
        var b = SyntheticHistory.Generate(First, Last, LoadedAt);

        Assert.Equal(a.Orders.Rows.Count, b.Orders.Rows.Count);
        Assert.Equal(a.Orders.Rows[0]["OrderId"], b.Orders.Rows[0]["OrderId"]);
        Assert.Equal(Sum(a.Orders, "Total"), Sum(b.Orders, "Total"));
    }

    [Fact]
    public void EverythingIsFlaggedSyntheticAndInsideThePeriod()
    {
        var history = SyntheticHistory.Generate(First, Last, LoadedAt);
        var end = new DateTimeOffset(Last.AddDays(1).ToDateTime(TimeOnly.MinValue), BusinessCalendar.Offset);

        Assert.All(history.Orders.Rows.Cast<DataRow>(), row =>
        {
            Assert.True((bool)row["IsSynthetic"]);
            Assert.True((DateTimeOffset)row["CreatedAt"] < end);
        });
        Assert.All(history.Payments.Rows.Cast<DataRow>(), row => Assert.True((bool)row["IsSynthetic"]));
    }

    [Fact]
    public void PaidOrdersMatchPaidPaymentsAndCancelledOrdersHaveNoPayment()
    {
        var history = SyntheticHistory.Generate(First, Last, LoadedAt);
        var orders = history.Orders.Rows.Cast<DataRow>().ToList();
        var payments = history.Payments.Rows.Cast<DataRow>().ToDictionary(r => (Guid)r["OrderId"]);

        foreach (var order in orders)
        {
            var status = (string)order["Status"];
            var hasPayment = payments.TryGetValue((Guid)order["OrderId"], out var payment);
            if (status == "Cancelled")
            {
                Assert.False(hasPayment);
                continue;
            }

            Assert.True(hasPayment);
            Assert.Equal(status == "Paid", (string)payment!["Status"] == "Paid");
            Assert.Equal((decimal)order["Total"], (decimal)payment["Amount"]);
        }
    }

    [Fact]
    public void BlackFridaySellsMoreThanANormalFriday()
    {
        var history = SyntheticHistory.Generate(First, Last, LoadedAt);
        var perDay = history.Orders.Rows.Cast<DataRow>()
            .GroupBy(r => (int)r["CreatedDateKey"])
            .ToDictionary(g => g.Key, g => g.Count());

        Assert.True(perDay[20261127] > 2 * perDay[20261120]);
    }

    [Fact]
    public void ApprovalRateLooksLikeARealPaymentProvider()
    {
        var history = SyntheticHistory.Generate(First, Last, LoadedAt);
        var statuses = history.Payments.Rows.Cast<DataRow>().Select(r => (string)r["Status"]).ToList();
        var approval = statuses.Count(s => s == "Paid") / (double)statuses.Count;

        Assert.InRange(approval, 0.88, 0.96);
    }

    private static decimal Sum(DataTable table, string column) => table.Rows.Cast<DataRow>().Sum(r => (decimal)r[column]);
}
