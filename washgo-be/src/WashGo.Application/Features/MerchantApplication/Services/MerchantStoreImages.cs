using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using WashGo.Domain.Entities.Partner;

namespace WashGo.Application.Features.MerchantApplication.Services;

public class MerchantStoreImages(IRepository<MerchantImage, Guid> images, IAsyncQueryableExecuter queries)
    : ITransientDependency
{
    public async Task<Dictionary<Guid, List<string>>> ReadAsync(Guid[] merchantIds)
    {
        if (merchantIds.Length == 0)
            return [];

        var rows = await queries.ToListAsync((await images.GetQueryableAsync())
            .Where(x => merchantIds.Contains(x.MerchantId) && x.ImageType == "store" && x.SecureUrl.Trim() != "")
            .OrderBy(x => x.DisplayOrder).ThenBy(x => x.Id)
            .Select(x => new { x.MerchantId, x.SecureUrl }));
        return rows.GroupBy(x => x.MerchantId)
            .ToDictionary(group => group.Key, group => group.Select(x => x.SecureUrl).ToList());
    }
}
