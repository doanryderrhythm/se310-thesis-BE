using AuthApi.Features.Orders;
using Xunit;

namespace AuthApi.UnitTests;

public sealed class OrderPricingTests
{
    [Fact]
    public void AllocateItemDiscounts_AllLines_ProportionalAndReconcilesRemainderOnLastLine()
    {
        var lines = new (long VariantId, long CategoryId, double Gross)[]
        {
            (1, 1, 100_000),
            (2, 1, 100_000),
            (3, 2, 100_000)
        };

        var result = OrderPricing.AllocateItemDiscounts(lines, 10_000, "all", null);

        Assert.Equal(3, result.Length);
        Assert.Equal(3_333, result[0].DiscountAmount);
        Assert.Equal(96_667, result[0].LineTotal);
        Assert.Equal(3_333, result[1].DiscountAmount);
        Assert.Equal(96_667, result[1].LineTotal);
        Assert.Equal(3_334, result[2].DiscountAmount);
        Assert.Equal(96_666, result[2].LineTotal);
        Assert.Equal(10_000, result.Sum(x => x.DiscountAmount));
    }

    [Fact]
    public void AllocateItemDiscounts_CategoryScoped_AllocatesOnlyToEligibleLines()
    {
        var lines = new (long VariantId, long CategoryId, double Gross)[]
        {
            (1, 10, 100_000),
            (2, 10, 200_000),
            (3, 99, 500_000) // ineligible category on the last line
        };

        var result = OrderPricing.AllocateItemDiscounts(lines, 30_000, "categories", new long[] { 10 });

        Assert.Equal((10_000, 90_000), result[0]);
        Assert.Equal((20_000, 180_000), result[1]);
        Assert.Equal((0, 500_000), result[2]);
        Assert.Equal(30_000, result.Sum(x => x.DiscountAmount));
    }

    [Fact]
    public void AllocateItemDiscounts_ZeroDiscount_LeavesLineTotalEqualGross()
    {
        var lines = new (long VariantId, long CategoryId, double Gross)[]
        {
            (1, 1, 199_000),
            (2, 2, 249_000)
        };

        var result = OrderPricing.AllocateItemDiscounts(lines, 0, "all", null);

        Assert.Equal((0, 199_000), result[0]);
        Assert.Equal((0, 249_000), result[1]);
    }

    [Fact]
    public void AllocateItemDiscounts_SmallLastEligibleLine_RedistributesLeftoverToGuaranteeExactTotal()
    {
        var lines = new (long VariantId, long CategoryId, double Gross)[]
        {
            (1, 1, 100),
            (2, 1, 100),
            (3, 1, 100),
            (4, 1, 1)
        };

        var result = OrderPricing.AllocateItemDiscounts(lines, 299, "all", null);

        Assert.Equal(299, result.Sum(x => x.DiscountAmount));
        for (var i = 0; i < lines.Length; i++)
        {
            Assert.InRange(result[i].DiscountAmount, 0, lines[i].Gross);
            Assert.Equal(lines[i].Gross - result[i].DiscountAmount, result[i].LineTotal);
        }
    }

    [Theory]
    [InlineData(300_000, 0, 30_000, 0, 330_000, 0, 30_000)]       // normal order
    [InlineData(600_000, 50_000, 0, 0, 550_000, 0, 0)]             // threshold-free order
    [InlineData(300_000, 0, 30_000, 30_000, 300_000, 30_000, 0)]   // free_shipping coupon
    [InlineData(300_000, 0, 30_000, 0, 300_000, 30_000, 0)]        // legacy free_shipping without stored field
    public void ShippingHelpers_ReturnExpectedDiscountAndNetRevenue(
        double subtotal, double discountAmount, double shippingFee, double shippingDiscount,
        double totalAmount, double expectedShippingDiscount, double expectedNetShipping)
    {
        var resolvedDiscount = OrderPricing.ResolveShippingDiscount(
            subtotal, discountAmount, shippingFee, shippingDiscount, totalAmount);
        var netShipping = OrderPricing.NetShippingRevenue(subtotal, discountAmount, totalAmount);

        Assert.Equal(expectedShippingDiscount, resolvedDiscount);
        Assert.Equal(expectedNetShipping, netShipping);
    }
}
