using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;
using WashGo.Application.Contracts.Features.AuditContracts.Results;
using WashGo.Domain.Entities.Feedback;
using WashGo.Domain.Entities.Payment;
using Order = WashGo.Domain.Entities.WashOrder.WashOrder;

namespace WashGo.Application.Features.AuditApplication.Services;

public partial class AuditLogAppService
{
    private async Task ResolveResourceCodesAsync(List<AuditLogDto> rows)
    {
        // All audit endpoints are AdminOnly. Never widen order visibility for another role.
        if (!CurrentUser.IsInRole("Admin")) return;
        var ids = rows.Where(x => Guid.TryParse(x.ResourceId, out _))
            .GroupBy(x => x.ResourceType)
            .ToDictionary(x => x.Key, x => x.Select(r => Guid.Parse(r.ResourceId!)).Distinct().ToList());
        List<Guid> For(string type) => ids.GetValueOrDefault(type) ?? [];
        var links = new Dictionary<(string Type, Guid Id), Guid>();
        foreach (var type in new[] { "Order", "WashOrder" })
            foreach (var id in For(type)) links[(type, id)] = id;
        var ratings = For("OrderRating");
        var ratingQuery = await LazyServiceProvider.LazyGetRequiredService<IRepository<OrderRating, Guid>>().GetQueryableAsync();
        foreach (var row in await AsyncExecuter.ToListAsync(ratingQuery.Where(x => ratings.Contains(x.Id))
                     .Select(x => new { x.Id, x.OrderId })))
            links[("OrderRating", row.Id)] = row.OrderId;
        var incidents = For("Incident");
        var incidentQuery = await LazyServiceProvider.LazyGetRequiredService<IRepository<Incident, Guid>>().GetQueryableAsync();
        foreach (var row in await AsyncExecuter.ToListAsync(incidentQuery.Where(x => incidents.Contains(x.Id))
                     .Select(x => new { x.Id, x.OrderId })))
            links[("Incident", row.Id)] = row.OrderId;
        var refunds = For("RefundRequest");
        var refundQuery = await LazyServiceProvider.LazyGetRequiredService<IRepository<RefundRequest, Guid>>().GetQueryableAsync();
        foreach (var row in await AsyncExecuter.ToListAsync(refundQuery.Where(x => refunds.Contains(x.Id))
                     .Select(x => new { x.Id, x.OrderId })))
            links[("RefundRequest", row.Id)] = row.OrderId;
        var orderIds = links.Values.Distinct().ToList();
        var orders = await LazyServiceProvider.LazyGetRequiredService<IRepository<Order, Guid>>().GetQueryableAsync();
        var codes = (await AsyncExecuter.ToListAsync(orders.Where(x => orderIds.Contains(x.Id))
            .Select(x => new { x.Id, x.OrderCode }))).ToDictionary(x => x.Id, x => x.OrderCode);
        foreach (var row in rows)
            if (Guid.TryParse(row.ResourceId, out var id) &&
                links.TryGetValue((row.ResourceType, id), out var orderId) && codes.TryGetValue(orderId, out var code))
                row.ResourceCode = AuditLogWriter.PublicResourceCode(row.ResourceType, code);
    }
}
