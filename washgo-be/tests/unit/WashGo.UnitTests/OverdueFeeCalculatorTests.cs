using WashGo.Application.Features.PaymentApplication.Services;
using WashGo.Domain.Entities.SystemConfig;
using WashGo.Domain.Entities.WashOrder;
using WashGo.Domain.Shared.Enums;

namespace WashGo.UnitTests;

/// <summary>Defaults: 10 000 / 20 000 / 50 000 for the first three overdue days, then 100 000 per started day.</summary>
public class OverdueFeeCalculatorTests
{
    private static readonly DateTime Deadline = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
    private static readonly SystemSetting Settings = new();

    [Fact]
    public void No_fee_without_deadline_or_before_it()
    {
        Assert.Equal(0m, OverdueFeeCalculator.Calculate(null, Deadline, Settings));
        Assert.Equal(0m, OverdueFeeCalculator.Calculate(Deadline, Deadline, Settings));
        Assert.Equal(0m, OverdueFeeCalculator.Calculate(Deadline, Deadline.AddMinutes(-1), Settings));
    }

    [Theory]
    [InlineData(1, 10_000)]          // first second of day 1
    [InlineData(24 * 3600, 10_000)]  // exactly 24 h is still day 1
    [InlineData(24 * 3600 + 1, 30_000)]
    [InlineData(48 * 3600 + 1, 80_000)]
    [InlineData(72 * 3600 + 1, 180_000)]
    [InlineData(5 * 24 * 3600, 280_000)]
    public void Each_started_day_uses_its_band(int overdueSeconds, decimal expected)
    {
        Assert.Equal(expected, OverdueFeeCalculator.Calculate(Deadline, Deadline.AddSeconds(overdueSeconds), Settings));
    }

    [Fact]
    public void Storage_fee_charges_at_least_one_day_once_moved()
    {
        Assert.Equal(0m, OverdueFeeCalculator.CalculateStorageFee(null, Deadline, Settings));
        Assert.Equal(0m, OverdueFeeCalculator.CalculateStorageFee(Deadline, Deadline, Settings));
        Assert.Equal(100_000m, OverdueFeeCalculator.CalculateStorageFee(Deadline, Deadline.AddMinutes(5), Settings));
        Assert.Equal(200_000m, OverdueFeeCalculator.CalculateStorageFee(Deadline, Deadline.AddHours(25), Settings));
    }

    [Theory]
    [InlineData(WashOrderStatus.Completed)]
    [InlineData(WashOrderStatus.Returned)]
    public void Finished_orders_report_the_fee_frozen_on_the_order(WashOrderStatus status)
    {
        var order = new WashOrder { Status = status, OverdueFeeTotal = 12_345m, PickupDeadline = Deadline };
        Assert.Equal(12_345m, OverdueFeeCalculator.GetTotalStorageDue(order, Deadline.AddDays(9), Settings));
    }

    [Fact]
    public void Order_in_storage_adds_running_storage_fee_to_accumulated_fee()
    {
        var order = new WashOrder
        {
            Status = WashOrderStatus.MovedToStorage, AccumulatedStorageFee = 80_000m, MovedToStorageAt = Deadline
        };
        Assert.Equal(180_000m, OverdueFeeCalculator.GetTotalStorageDue(order, Deadline.AddHours(2), Settings));
    }

    [Theory]
    [InlineData(WashOrderStatus.TransferringToStorage)]
    [InlineData(WashOrderStatus.ReturningFromStorage)]
    public void Orders_in_transit_do_not_accrue_more(WashOrderStatus status)
    {
        var order = new WashOrder { Status = status, AccumulatedStorageFee = 80_000m, PickupDeadline = Deadline };
        Assert.Equal(80_000m, OverdueFeeCalculator.GetTotalStorageDue(order, Deadline.AddDays(3), Settings));
    }

    [Fact]
    public void Order_waiting_in_return_locker_adds_locker_overdue_fee()
    {
        var order = new WashOrder { Status = WashOrderStatus.ReadyToReturn, AccumulatedStorageFee = 5_000m, PickupDeadline = Deadline };
        Assert.Equal(15_000m, OverdueFeeCalculator.GetTotalStorageDue(order, Deadline.AddHours(1), Settings));
    }

    [Fact]
    public void Legacy_order_keeps_locker_fee_frozen_at_transfer_plus_warehouse_fee()
    {
        var order = new WashOrder
        {
            StorageWorkflowVersion = 0, PickupDeadline = Deadline, MovedToStorageAt = Deadline.AddDays(3),
            LockerOverdueFeeAtStorageTransfer = 70_000m
        };
        Assert.Equal(170_000m, OverdueFeeCalculator.GetTotalStorageDue(order, Deadline.AddDays(3).AddHours(1), Settings));
        order.LockerOverdueFeeAtStorageTransfer = null; // recomputed from the deadline up to the transfer
        Assert.Equal(180_000m, OverdueFeeCalculator.GetTotalStorageDue(order, Deadline.AddDays(3).AddHours(1), Settings));
    }

    [Fact]
    public void Legacy_order_not_moved_uses_locker_fee_only()
    {
        var order = new WashOrder { StorageWorkflowVersion = 0, PickupDeadline = Deadline };
        Assert.Equal(10_000m, OverdueFeeCalculator.GetTotalStorageDue(order, Deadline.AddHours(1), Settings));
    }

    [Fact]
    public void Transfer_to_storage_is_due_only_after_72_hours()
    {
        Assert.False(OverdueFeeCalculator.IsTransferToStorageDue(null, Deadline));
        Assert.False(OverdueFeeCalculator.IsTransferToStorageDue(Deadline, Deadline.AddHours(72)));
        Assert.True(OverdueFeeCalculator.IsTransferToStorageDue(Deadline, Deadline.AddHours(72).AddSeconds(1)));
    }
}
