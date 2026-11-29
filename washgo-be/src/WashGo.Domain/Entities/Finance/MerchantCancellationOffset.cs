using System;
using Volo.Abp.Domain.Entities;

namespace WashGo.Domain.Entities.Finance;

public class MerchantCancellationOffset : Entity<Guid>
{
    protected MerchantCancellationOffset() { }
    public MerchantCancellationOffset(Guid id) : base(id) { }

    public Guid OrderId { get; set; }
    public Guid MerchantId { get; set; }
    public DateTime RecordedAt { get; set; }
    public decimal Amount { get; set; }
    public decimal Commission { get; set; }
    public long Points { get; set; }
    public bool IsFeeIncome { get; set; }
    public Guid? SettlementId { get; set; }
}
