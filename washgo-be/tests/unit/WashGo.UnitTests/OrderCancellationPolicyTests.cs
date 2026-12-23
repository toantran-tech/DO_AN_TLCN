using WashGo.Domain.Entities.SystemConfig;
using WashGo.Domain.Entities.WashOrder;
using WashGo.Domain.Shared.Enums;

namespace WashGo.UnitTests;

/// <summary>UC 1.2.7: free while the box is reserved, 30% after the deposit deadline or once deposited, 50% after collection.</summary>
public class OrderCancellationPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);

    private static WashOrder Order(WashOrderStatus status, decimal total = 200_000m, decimal final = 180_000m) => new()
    {
        Status = status, TotalAmount = total, FinalAmount = final, PaymentStatus = PaymentStatus.Unpaid,
        DepositDeadline = Now.AddMinutes(10)
    };

    private static (bool Ok, decimal Basis, int Percent, decimal Fee) Quote(WashOrder order, SystemSetting? settings = null)
    {
        var ok = OrderCancellationPolicy.TryCalculate(order, Now, settings ?? new SystemSetting(), out var basis, out var percent, out var fee);
        return (ok, basis, percent, fee);
    }

    [Fact]
    public void Pending_before_deposit_deadline_is_free()
    {
        var q = Quote(Order(WashOrderStatus.Pending));
        Assert.True(q.Ok);
        Assert.Equal(0, q.Percent);
        Assert.Equal(0m, q.Fee);
    }

    [Fact]
    public void Pending_after_deposit_deadline_charges_late_percent_of_total()
    {
        var order = Order(WashOrderStatus.Pending);
        order.DepositDeadline = Now.AddSeconds(-1);
        var q = Quote(order);
        Assert.True(q.Ok);
        Assert.Equal(30, q.Percent);
        Assert.Equal(200_000m, q.Basis);
        Assert.Equal(60_000m, q.Fee);
    }

    [Fact]
    public void Pending_exactly_at_deadline_is_still_free()
    {
        var order = Order(WashOrderStatus.Pending);
        order.DepositDeadline = Now;
        Assert.Equal(0m, Quote(order).Fee);
    }

    [Theory]
    [InlineData(WashOrderStatus.Deposited)]
    [InlineData(WashOrderStatus.MerchantAssigned)]
    [InlineData(WashOrderStatus.CollectionShipperAssigned)]
    public void Goods_still_in_deposit_locker_charge_deposited_percent_of_total(WashOrderStatus status)
    {
        var q = Quote(Order(status));
        Assert.True(q.Ok);
        Assert.Equal(30, q.Percent);
        Assert.Equal(60_000m, q.Fee);
    }

    [Fact]
    public void Collected_with_confirmed_weight_charges_collected_percent_of_final_amount()
    {
        var order = Order(WashOrderStatus.Collected);
        order.ActualWeightKg = 4.5m;
        var q = Quote(order);
        Assert.True(q.Ok);
        Assert.Equal(50, q.Percent);
        Assert.Equal(180_000m, q.Basis);
        Assert.Equal(90_000m, q.Fee);
    }

    [Fact]
    public void Collected_with_confirmed_actuals_but_no_weight_still_uses_final_amount()
    {
        var order = Order(WashOrderStatus.Collected);
        order.ActualsConfirmedAt = Now.AddHours(-1);
        Assert.Equal(90_000m, Quote(order).Fee);
    }

    [Fact]
    public void Collected_before_actuals_are_confirmed_cannot_be_quoted()
    {
        Assert.False(Quote(Order(WashOrderStatus.Collected)).Ok);
    }

    [Theory]
    [InlineData(WashOrderStatus.Washing)]
    [InlineData(WashOrderStatus.ReadyToReturn)]
    [InlineData(WashOrderStatus.Completed)]
    [InlineData(WashOrderStatus.Cancelled)]
    public void Orders_past_collection_cannot_be_cancelled_by_policy(WashOrderStatus status)
    {
        Assert.False(Quote(Order(status)).Ok);
    }

    [Fact]
    public void Refunded_orders_are_never_quoted()
    {
        var order = Order(WashOrderStatus.Deposited);
        order.PaymentStatus = PaymentStatus.Refunded;
        Assert.False(Quote(order).Ok);
    }

    [Fact]
    public void Negative_basis_is_rejected()
    {
        Assert.False(Quote(Order(WashOrderStatus.Deposited, total: -1m)).Ok);
    }

    [Fact]
    public void Fee_rounds_half_away_from_zero_to_two_decimals()
    {
        var order = Order(WashOrderStatus.Collected, final: 1.05m);
        order.ActualWeightKg = 1m;
        Assert.Equal(0.53m, Quote(order).Fee);
    }

    [Fact]
    public void Terms_captured_on_the_order_win_over_current_settings()
    {
        var order = Order(WashOrderStatus.Deposited);
        OrderOperationalPolicy.Capture(order, new SystemSetting { CancelDepositedPercent = 20 });
        var q = Quote(order, new SystemSetting { CancelDepositedPercent = 40 });
        Assert.Equal(20, q.Percent);
        Assert.Equal(40_000m, q.Fee);
    }

    [Fact]
    public void Corrupt_captured_terms_fail_loudly()
    {
        var order = Order(WashOrderStatus.Deposited);
        order.OperationalSettingsJson = "null";
        Assert.Throws<InvalidOperationException>(() => Quote(order));
    }

    [Theory]
    [InlineData(30_000, 30_000, true)]
    [InlineData(30_000, 40_000, true)]
    [InlineData(30_000, 29_999, false)]
    public void Fee_is_settled_only_when_paid_in_full(decimal fee, decimal paid, bool settled)
    {
        var order = new WashOrder { CancelFeeAmount = fee, CancelFeePaidAmount = paid };
        Assert.Equal(settled, OrderCancellationPolicy.FeeSettled(order));
    }

    [Theory]
    [InlineData(WashOrderStatus.Cancelled, CancelledGoodsStatus.AtDepositLocker, true)]
    [InlineData(WashOrderStatus.Cancelled, CancelledGoodsStatus.AtReturnLocker, true)]
    [InlineData(WashOrderStatus.Cancelled, CancelledGoodsStatus.AtMerchant, false)]
    [InlineData(WashOrderStatus.Deposited, CancelledGoodsStatus.AtDepositLocker, false)]
    public void Locker_pickup_applies_to_cancelled_goods_left_in_a_locker(WashOrderStatus status, CancelledGoodsStatus goods, bool expected)
    {
        var order = new WashOrder { Status = status, CancelledGoodsStatus = goods };
        Assert.Equal(expected, OrderCancellationPolicy.IsLockerPickup(order));
    }
}
