using AuthApi.Features.Orders;
using AuthApi.Features.Returns;
using Xunit;

namespace AuthApi.UnitTests;

public sealed class ReturnRefundTests
{
    [Fact]
    public void RefundFor_FullAndPartialReturnOnDiscountedLine_UsesPostDiscountLineTotal()
    {
        var line = new OrderItemDocument
        {
            OrderItemId = 1,
            Quantity = 2,
            UnitPrice = 200_000,
            DiscountAmount = 40_000,
            LineTotal = 360_000
        };

        var partialRefund = ReturnService.RefundFor(line, 1);
        var fullRefund = ReturnService.RefundFor(line, 2);

        Assert.Equal(180_000, partialRefund);
        Assert.Equal(360_000, fullRefund);
        Assert.True(fullRefund <= line.LineTotal);
        Assert.True(fullRefund < line.Quantity * line.UnitPrice);
    }

    [Fact]
    public void RefundFor_ZeroLineQuantity_ReturnsZero()
    {
        var line = new OrderItemDocument
        {
            OrderItemId = 2,
            Quantity = 0,
            UnitPrice = 150_000,
            DiscountAmount = 0,
            LineTotal = 0
        };

        Assert.Equal(0, ReturnService.RefundFor(line, 1));
    }

    [Fact]
    public void RefundFor_RoundingPartialQuantity_NeverExceedsLineTotalWhenSummedAcrossUnits()
    {
        var line = new OrderItemDocument
        {
            OrderItemId = 3,
            Quantity = 3,
            UnitPrice = 100_000,
            DiscountAmount = 50_000,
            LineTotal = 250_000
        };

        var oneUnit = ReturnService.RefundFor(line, 1);
        var full = ReturnService.RefundFor(line, 3);

        Assert.Equal(83_333, oneUnit);
        Assert.Equal(250_000, full);
    }

    [Fact]
    public void RefundFor_MultiplePartialReturns_CapsFinalRefundSoSumNeverExceedsLineTotal()
    {
        var line = new OrderItemDocument
        {
            OrderItemId = 4,
            Quantity = 3,
            UnitPrice = 100_000,
            DiscountAmount = 100_000,
            LineTotal = 200_000
        };

        var first = ReturnService.RefundFor(line, 1, alreadyRefunded: 0);
        var second = ReturnService.RefundFor(line, 1, alreadyRefunded: first);
        var third = ReturnService.RefundFor(line, 1, alreadyRefunded: first + second);

        Assert.Equal(66_667, first);
        Assert.Equal(66_667, second);
        Assert.Equal(66_666, third);
        Assert.Equal(200_000, first + second + third);
    }
}
