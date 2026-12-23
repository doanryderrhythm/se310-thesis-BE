using AuthApi.Features.Orders;
using Xunit;

namespace AuthApi.UnitTests;

public sealed class OrderStateMachineTests
{
    [Fact]
    public void Options_FollowValidLifecycleAndCancellationGuards()
    {
        var pending = new OrderDocument { Status = OrderStatuses.Pending };
        Assert.Equal(
            [OrderStatuses.Confirmed, OrderStatuses.Cancelled],
            OrderStateMachine.Options(pending).Select(o => o.ToStatus).ToArray());

        var confirmed = new OrderDocument { Status = OrderStatuses.Confirmed };
        Assert.Equal(
            [OrderStatuses.Packing, OrderStatuses.Cancelled],
            OrderStateMachine.Options(confirmed).Select(o => o.ToStatus).ToArray());

        var packingCod = new OrderDocument
        {
            Status = OrderStatuses.Packing,
            PaymentMethod = PaymentMethods.Cod,
            PaymentStatus = PaymentStatuses.Unpaid
        };
        Assert.Equal(
            [OrderStatuses.Shipping, OrderStatuses.Cancelled],
            OrderStateMachine.Options(packingCod).Select(o => o.ToStatus).ToArray());

        var packingUnpaidTransfer = new OrderDocument
        {
            Status = OrderStatuses.Packing,
            PaymentMethod = PaymentMethods.BankTransfer,
            PaymentStatus = PaymentStatuses.Pending
        };
        Assert.Equal(
            [OrderStatuses.Cancelled],
            OrderStateMachine.Options(packingUnpaidTransfer).Select(o => o.ToStatus).ToArray());

        var shipping = new OrderDocument { Status = OrderStatuses.Shipping };
        Assert.Equal(
            [OrderStatuses.Delivered, OrderStatuses.DeliveryFailed],
            OrderStateMachine.Options(shipping).Select(o => o.ToStatus).ToArray());

        var delivered = new OrderDocument { Status = OrderStatuses.Delivered };
        Assert.Empty(OrderStateMachine.Options(delivered));

        var cancelled = new OrderDocument { Status = OrderStatuses.Cancelled };
        Assert.Empty(OrderStateMachine.Options(cancelled));
    }

    [Fact]
    public void DeliveryFailed_AllowsRedeliverUpToTwoAttempts_UnlessCustomerRefused()
    {
        var oneAttempt = new OrderDocument
        {
            Status = OrderStatuses.DeliveryFailed,
            DeliveryAttempts = [new DeliveryAttemptDocument { AttemptNumber = 1, Reason = "unreachable" }]
        };
        Assert.True(OrderStateMachine.CanRedeliver(oneAttempt));
        Assert.Equal(
            [OrderStatuses.Shipping, OrderStatuses.ReturningToSeller],
            OrderStateMachine.Options(oneAttempt).Select(o => o.ToStatus).ToArray());

        var twoAttempts = new OrderDocument
        {
            Status = OrderStatuses.DeliveryFailed,
            DeliveryAttempts =
            [
                new DeliveryAttemptDocument { AttemptNumber = 1, Reason = "unreachable" },
                new DeliveryAttemptDocument { AttemptNumber = 2, Reason = "reschedule" }
            ]
        };
        Assert.False(OrderStateMachine.CanRedeliver(twoAttempts));
        Assert.Equal(
            [OrderStatuses.ReturningToSeller],
            OrderStateMachine.Options(twoAttempts).Select(o => o.ToStatus).ToArray());

        var refused = new OrderDocument
        {
            Status = OrderStatuses.DeliveryFailed,
            DeliveryAttempts = [new DeliveryAttemptDocument { AttemptNumber = 1, Reason = OrderStateMachine.CustomerRefused }]
        };
        Assert.False(OrderStateMachine.CanRedeliver(refused));
        Assert.Equal(
            [OrderStatuses.ReturningToSeller],
            OrderStateMachine.Options(refused).Select(o => o.ToStatus).ToArray());
    }
}
