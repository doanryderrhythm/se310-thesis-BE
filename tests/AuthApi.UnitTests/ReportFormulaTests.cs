using AuthApi.Features.Orders;
using AuthApi.Features.Reports;
using Xunit;

namespace AuthApi.UnitTests;

public sealed class ReportFormulaTests
{
    [Fact]
    public void AggregateSeries_IncludesFreeShippingCancelledAndRefunds_SatisfiesRevenueIdentities()
    {
        var from = new DateOnly(2026, 12, 10);
        var to = new DateOnly(2026, 12, 11);
        var day1Utc = new DateTime(2026, 12, 10, 5, 0, 0, DateTimeKind.Utc); // 12:00 VN
        var day2Utc = new DateTime(2026, 12, 11, 5, 0, 0, DateTimeKind.Utc); // 12:00 VN

        var placed = new List<ReportService.PlacedOrderMetric>
        {
            new(day1Utc, OrderStatuses.Delivered),
            new(day1Utc, OrderStatuses.Delivered),
            new(day2Utc, OrderStatuses.Cancelled)
        };

        var delivered = new List<ReportService.DeliveredOrderMetric>
        {
            // Order 1: subtotal 200k, coupon 20k, shipping 30k => total 210k
            new(1, day1Utc, TotalAmount: 210_000, Subtotal: 200_000, DiscountAmount: 20_000),
            // Order 2: subtotal 300k, free_shipping coupon => shipping 0, total 300k
            new(2, day2Utc, TotalAmount: 300_000, Subtotal: 300_000, DiscountAmount: 0)
        };

        var unitsByOrder = new Dictionary<long, int> { [1] = 2, [2] = 1 };
        var refunds = new List<ReportService.RefundMetric>
        {
            new(day2Utc, 90_000)
        };

        var (kpis, series) = ReportService.AggregateSeries(
            from, to, "day", placed, delivered, unitsByOrder, refunds);

        Assert.Equal(2, series.Length);
        Assert.Equal(3, kpis.OrderCount);
        Assert.Equal(2, kpis.DeliveredCount);
        Assert.Equal(1, kpis.CancelledCount);
        Assert.Equal(3, kpis.UnitsSold);
        Assert.Equal(480_000, kpis.MerchandiseRevenue);
        Assert.Equal(30_000, kpis.ShippingRevenue);
        Assert.Equal(510_000, kpis.GrossRevenue);
        Assert.Equal(90_000, kpis.RefundAmount);
        Assert.Equal(420_000, kpis.NetRevenue);

        Assert.Equal(kpis.GrossRevenue, kpis.MerchandiseRevenue + kpis.ShippingRevenue);
        Assert.Equal(kpis.NetRevenue, kpis.GrossRevenue - kpis.RefundAmount);
        foreach (var point in series)
        {
            Assert.Equal(point.GrossRevenue, point.MerchandiseRevenue + point.ShippingRevenue);
            Assert.Equal(point.NetRevenue, point.GrossRevenue - point.RefundAmount);
        }
    }
}
