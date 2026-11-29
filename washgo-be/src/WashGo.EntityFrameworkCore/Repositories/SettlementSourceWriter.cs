using Microsoft.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using WashGo.Domain.Entities.Finance;
using WashGo.EntityFrameworkCore.EntityFrameworkCore;
namespace WashGo.EntityFrameworkCore.Repositories;
public class SettlementSourceWriter(IDbContextProvider<WashGoDbContext> contexts) : ISettlementSourceWriter, ITransientDependency
{
    public async Task<bool> AttachAsync(Guid id, List<Guid> payments, List<Guid> refunds,
        List<Guid> cancellations, List<Guid> storage)
    {
        var db = await contexts.GetDbContextAsync();
        var p = await db.PaymentTransactions.Where(x => payments.Contains(x.Id) && x.SettlementId == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.SettlementId, id));
        var r = await db.RefundRequests.Where(x => refunds.Contains(x.Id) && x.SettlementId == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.SettlementId, id));
        var offsets = await db.MerchantCancellationOffsets.Where(x => payments.Contains(x.Id) && x.SettlementId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.SettlementId, id));
        var c = await db.PaymentTransactions.Where(x => cancellations.Contains(x.Id) && x.CancellationSettlementId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CancellationSettlementId, id));
        var s = await db.MerchantStorageAllocations.Where(x => storage.Contains(x.Id) && x.SettlementId == null)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.SettlementId, id));
        return p + offsets == payments.Count && r == refunds.Count && c == cancellations.Count && s == storage.Count;
    }
}
