using Volo.Abp.Domain.Entities;

namespace WashGo.Domain.Entities.Finance;

public class MerchantStorageAllocation : Entity<Guid>
{
    protected MerchantStorageAllocation() { }
    public MerchantStorageAllocation(Guid id) : base(id) { }

    public Guid PaymentTransactionId { get; set; }
    public Guid StorageCycleId { get; set; }
    public Guid MerchantId { get; set; }
    public decimal Amount { get; set; }
    public decimal Rate { get; set; }
    public decimal Commission { get; set; }
    public Guid? SettlementId { get; set; }
}
