using Volo.Abp.Domain.Repositories;
using System.Linq.Expressions;
using WashGo.Application.Contracts.Features.CustomerContracts.Queries;
using WashGo.Application.Contracts.Features.CustomerContracts.Results;
using WashGo.Application.Contracts.Features.CustomerContracts.Services;
using WashGo.Core.Domain.Shared.Bases;
using WashGo.Domain.Entities.Locker;
using WashGo.Domain.Entities.Partner;
using WashGo.Domain.Entities.WashService;
using WashGo.Domain.Shared.Enums;
using WashGo.Domain.Shared.Validation;
using System.Net;

namespace WashGo.Application.Features.CustomerApplication.Services;

public class CustomerCatalogAppService : WashGoAppService, ICustomerCatalogAppService
{
    private readonly IRepository<WashService, Guid> _services;
    private readonly IRepository<Locker, Guid> _lockers;
    private readonly IRepository<LockerBox, Guid> _slots;
    private readonly IRepository<Merchant, Guid> _merchants;
    private readonly IRepository<LockerMerchant, Guid> _lockerMerchants;

    public CustomerCatalogAppService(
        IRepository<WashService, Guid> services,
        IRepository<Locker, Guid> lockers,
        IRepository<LockerBox, Guid> slots,
        IRepository<Merchant, Guid> merchants,
        IRepository<LockerMerchant, Guid> lockerMerchants)
    {
        _services = services;
        _lockers = lockers;
        _slots = slots;
        _merchants = merchants;
        _lockerMerchants = lockerMerchants;
    }

    // Shared catalog: one price per service for every Merchant (Admin approves Merchant proposals).
    public async Task<PaginatedResult<CustomerServiceCatalogDto>> GetServicesAsync(CustomerServiceFilterQuery filter)
    {
        if (filter.Keyword?.Length > 200 || (filter.ServiceTypes?.Length ?? 0) > 20 ||
            (filter.PriceRanges?.Length ?? 0) > 20 || (filter.SortBy?.Length ?? 0) > 5)
            return new PaginatedResult<CustomerServiceCatalogDto> { Succeeded = false, StatusCode = HttpStatusCode.BadRequest,
                Message = "Keyword tối đa 200 ký tự; tối đa 20 loại, 20 khoảng giá và 5 tiêu chí sắp xếp." };
        var sorts = filter.SortBy ?? [];
        var serviceTypes = (filter.ServiceTypes ?? []).Distinct().ToArray();
        var ranges = filter.PriceRanges ?? [];
        var categoryIds = (filter.CategoryIds ?? []).Distinct().ToArray();
        if (categoryIds.Length > 100 || categoryIds.Contains(Guid.Empty)) return new() { StatusCode = HttpStatusCode.BadRequest, Message = "Invalid categoryIds (maximum 100 UUIDs)." };
        string? error = sorts.Any(sort => sort == null ||
            sort.Field?.Trim().ToLowerInvariant() is not ("name" or "unitprice" or "price"))
            ? "SortBy.Field chỉ chấp nhận Name hoặc UnitPrice (price)."
            : serviceTypes.Any(type => !Enum.IsDefined(type))
                ? "ServiceTypes chứa loại dịch vụ không hợp lệ."
                : ranges.Any(range => range == null ||
                    (!range.MinPrice.HasValue && !range.MaxPrice.HasValue) ||
                    range.MinPrice is < 0 || range.MaxPrice is < 0 ||
                    (range.MinPrice.HasValue && range.MaxPrice.HasValue && range.MinPrice.Value > range.MaxPrice.Value))
                    ? "Mỗi khoảng giá phải có ít nhất một đầu mút, giá không âm và giá tối thiểu không lớn hơn giá tối đa."
                    : null;
        if (error != null)
            return new PaginatedResult<CustomerServiceCatalogDto>
            {
                StatusCode = HttpStatusCode.BadRequest,
                Succeeded = false,
                Message = error
            };

        var (page, take) = NormalizePaging(filter.Page, filter.Take);
        var services = await _services.GetQueryableAsync();
        var query = services.Where(service => !service.IsDeleted && service.IsActive
            && service.ApprovalStatus == ServiceApprovalStatus.Approved && service.UnitPrice > 0 && service.Category.IsActive && !service.Category.IsDeleted);

        if (categoryIds.Length > 0) query = query.Where(x => categoryIds.Contains(x.CategoryId));
        if (serviceTypes.Length > 0)
        {
            // Legacy filter: the seed categories of these types (classification is by category only).
            var legacyCategories = serviceTypes.Select(x => ServiceCategoryRules.LegacyId((int)x)).ToArray();
            query = query.Where(x => legacyCategories.Contains(x.CategoryId));
        }
        if (ranges.Length > 0)
        {
            // Build one SQL predicate: OR within price ranges, AND with other criteria.
            // Avoid compiling the predicate or filtering in memory before paging.
            var service = Expression.Parameter(typeof(WashService), "service");
            var price = Expression.Property(service, nameof(WashService.UnitPrice));
            Expression anyRange = Expression.Constant(false);
            foreach (var range in ranges)
            {
                Expression match = Expression.Constant(true);
                if (range.MinPrice.HasValue)
                    match = Expression.AndAlso(match, Expression.GreaterThanOrEqual(price, Expression.Constant(range.MinPrice.Value)));
                if (range.MaxPrice.HasValue)
                    match = Expression.AndAlso(match, Expression.LessThanOrEqual(price, Expression.Constant(range.MaxPrice.Value)));
                anyRange = Expression.OrElse(anyRange, match);
            }
            query = query.Where(Expression.Lambda<Func<WashService, bool>>(anyRange, service));
        }
        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var term = filter.Keyword.Trim().ToLower();
            query = query.Where(x => x.Name.ToLower().Contains(term) || x.Code.ToLower().Contains(term));
        }

        var total = await AsyncExecuter.CountAsync(query);
        IOrderedQueryable<WashService>? ordered = null;
        foreach (var sort in sorts)
        {
            if (sort.Field.Trim().Equals("name", StringComparison.OrdinalIgnoreCase))
                ordered = ordered == null
                    ? (sort.IsDescending ? query.OrderByDescending(x => x.Name) : query.OrderBy(x => x.Name))
                    : (sort.IsDescending ? ordered.ThenByDescending(x => x.Name) : ordered.ThenBy(x => x.Name));
            else
                ordered = ordered == null
                    ? (sort.IsDescending ? query.OrderByDescending(x => x.UnitPrice) : query.OrderBy(x => x.UnitPrice))
                    : (sort.IsDescending ? ordered.ThenByDescending(x => x.UnitPrice) : ordered.ThenBy(x => x.UnitPrice));
        }
        ordered ??= query.OrderBy(x => x.Name);
        var list = await AsyncExecuter.ToListAsync(ordered.ThenBy(x => x.Id)
            .Skip((page - 1) * take).Take(take)
            .Select(x => new CustomerServiceCatalogDto
            {
                Id = x.Id, CategoryId = x.CategoryId, CategoryName = x.Category.Name, CategoryCode = x.Category.Code, CategoryIsActive = x.Category.IsActive, EffectiveIsActive = true,
                Code = x.Code,
                Name = x.Name,
                Description = x.Description,
                ServiceType = x.ServiceType,
                Unit = x.Unit,
                UnitPrice = x.UnitPrice,
                PricePerKg = x.PricePerKg,
                PricePerItem = x.PricePerItem,
                EstimatedDurationHours = x.EstimatedDurationHours,
                Images = x.Images
            }));
        return Success(list, total, page, take);
    }

    public async Task<BaseResponse<CustomerServiceCatalogDto>> GetServiceAsync(Guid id)
    {
        var services = await _services.GetQueryableAsync();
        var query = from service in services
                    where service.Id == id && !service.IsDeleted && service.IsActive
                        && service.ApprovalStatus == ServiceApprovalStatus.Approved && service.UnitPrice > 0 && service.Category.IsActive && !service.Category.IsDeleted
                    select new CustomerServiceCatalogDto
                    {
                        Id = service.Id, CategoryId = service.CategoryId, CategoryName = service.Category.Name, CategoryCode = service.Category.Code, CategoryIsActive = service.Category.IsActive, EffectiveIsActive = true,
                        Code = service.Code,
                        Name = service.Name,
                        Description = service.Description,
                        ServiceType = service.ServiceType,
                        Unit = service.Unit,
                        UnitPrice = service.UnitPrice,
                        PricePerKg = service.PricePerKg,
                        PricePerItem = service.PricePerItem,
                        EstimatedDurationHours = service.EstimatedDurationHours,
                        Images = service.Images
                    };
        var dto = await AsyncExecuter.FirstOrDefaultAsync(query);
        return dto == null ? NotFound<CustomerServiceCatalogDto>("Không tìm thấy dịch vụ đang bán.") : Success(dto);
    }

    public async Task<PaginatedResult<CustomerLockerCatalogDto>> GetLockersAsync(
        string? city, string? district, string? keyword, int page, int take,
        double? latitude = null, double? longitude = null, double? radiusKm = null)
    {
        if (keyword?.Length > 200 || city?.Length > 100 || district?.Length > 100)
            return LockerQueryError("InvalidLockerFilter", "Keyword tối đa 200 ký tự; city/district tối đa 100 ký tự.",
                keyword?.Length > 200 ? "keyword" : city?.Length > 100 ? "city" : "district");
        (page, take) = NormalizePaging(page, take);
        // UC 1.2.2: with the customer's position, show the distance and list the nearest lockers first.
        var hasPosition = latitude.HasValue && longitude.HasValue;
        if (latitude.HasValue != longitude.HasValue ||
            hasPosition && (!double.IsFinite(latitude!.Value) || !double.IsFinite(longitude!.Value) ||
                latitude is < -90 or > 90 || longitude is < -180 or > 180))
            return LockerQueryError("InvalidLocation", "Vị trí không hợp lệ.", "latitude", "longitude");
        // The search radius only narrows discovery around a position the customer chose to share.
        if (radiusKm.HasValue && !hasPosition)
            return LockerQueryError("LocationRequiredForRadius", "Cần gửi latitude và longitude khi lọc theo bán kính.", "latitude", "longitude");
        if (radiusKm.HasValue && (!double.IsFinite(radiusKm.Value) || radiusKm <= 0 || radiusKm > MaxLockerSearchRadiusKm))
            return LockerQueryError("InvalidRadius", $"Bán kính tìm kiếm phải lớn hơn 0 và tối đa {MaxLockerSearchRadiusKm} km.", "radiusKm");
        var lat = latitude ?? 0;
        var lng = longitude ?? 0;
        var lockers = await _lockers.GetQueryableAsync();
        var slots = await _slots.GetQueryableAsync();
        var merchants = await _merchants.GetQueryableAsync();
        var links = await _lockerMerchants.GetQueryableAsync();
        // A locker is open to customers while at least one active Merchant covers it within its service radius.
        var served = ServedLockerIds(lockers, links, merchants);
        var query = from locker in lockers
                    where !locker.IsDeleted && locker.Status == LockerStatus.Active
                        && served.Contains(locker.Id)
                        && slots.Any(slot => slot.LockerId == locker.Id && !slot.IsDeleted
                            && slot.Status == LockerBoxStatus.Available)
                    select new { locker };

        if (!string.IsNullOrWhiteSpace(city))
        {
            var term = city.Trim().ToLower();
            query = query.Where(x => x.locker.City.ToLower().Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(district))
        {
            var term = district.Trim().ToLower();
            query = query.Where(x => x.locker.District.ToLower().Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var term = keyword.Trim().ToLower();
            query = query.Where(x => x.locker.Name.ToLower().Contains(term)
                || x.locker.Code.ToLower().Contains(term)
                || x.locker.Address.ToLower().Contains(term));
        }

        const double Rad = Math.PI / 180;
        var withDistance = query.Select(x => new
        {
            x.locker,
            // Haversine, translated to SQL so sorting and paging stay on the server.
            distance = 2 * MerchantCoverage.EarthRadiusKm * Math.Asin(Math.Sqrt(
                Math.Pow(Math.Sin((x.locker.Latitude - lat) * Rad / 2), 2) +
                Math.Cos(lat * Rad) * Math.Cos(x.locker.Latitude * Rad) *
                Math.Pow(Math.Sin((x.locker.Longitude - lng) * Rad / 2), 2)))
        });
        // Filter on the unrounded distance over the whole eligible set, before counting and paging.
        if (radiusKm.HasValue)
        {
            var radius = radiusKm.Value;
            withDistance = withDistance.Where(x => x.distance <= radius);
        }
        var ordered = hasPosition
            ? withDistance.OrderBy(x => x.distance).ThenBy(x => x.locker.Id)
            : withDistance.OrderBy(x => x.locker.Name).ThenBy(x => x.locker.Id);

        var total = await AsyncExecuter.CountAsync(withDistance);
        var list = await AsyncExecuter.ToListAsync(ordered
            .Skip((page - 1) * take).Take(take)
            .Select(x => new CustomerLockerCatalogDto
            {
                Id = x.locker.Id,
                Code = x.locker.Code,
                Name = x.locker.Name,
                Address = x.locker.Address,
                Ward = x.locker.Ward,
                District = x.locker.District,
                City = x.locker.City,
                Latitude = x.locker.Latitude,
                Longitude = x.locker.Longitude,
                AvailableSlotCount = slots.Count(slot => slot.LockerId == x.locker.Id && !slot.IsDeleted
                    && slot.Status == LockerBoxStatus.Available),
                Description = x.locker.Description,
                Images = x.locker.Images,
                DistanceKm = hasPosition ? Math.Round(x.distance, 2) : null
            }));
        // UC 1.2.1 4a.
        var result = Success(list, total, page, take, total == 0
            ? radiusKm.HasValue ? $"Không có locker khả dụng trong bán kính {radiusKm.Value:0.##} km." : "Hiện tại không có locker khả dụng."
            : null);
        result.Meta = new
        {
            sortBy = hasPosition ? "Distance" : "Name",
            radiusKm,
            distanceUnit = "km",
            distanceDecimals = 2
        };
        return result;
    }

    /// <summary>
    /// Lockers with at least one active Merchant whose own service radius covers them (Haversine, unrounded). Same rule as
    /// LockerMerchantResolver used by order creation and assignment; legacy links outside the radius do not count.
    /// </summary>
    private static IQueryable<Guid> ServedLockerIds(IQueryable<Locker> lockers, IQueryable<LockerMerchant> links, IQueryable<Merchant> merchants)
    {
        const double Rad = Math.PI / 180;
        return from l in links
               join m in merchants on l.MerchantId equals m.Id
               join k in lockers on l.LockerId equals k.Id
               where m.Status == MerchantStatus.Active
                   && !(m.Latitude == 0 && m.Longitude == 0) && !(k.Latitude == 0 && k.Longitude == 0)
                   && 2 * MerchantCoverage.EarthRadiusKm * Math.Asin(Math.Sqrt(Math.Min(1.0,
                       Math.Pow(Math.Sin(((double)m.Latitude - k.Latitude) * Rad / 2), 2) +
                       Math.Cos(k.Latitude * Rad) * Math.Cos((double)m.Latitude * Rad) *
                       Math.Pow(Math.Sin(((double)m.Longitude - k.Longitude) * Rad / 2), 2)))) <= m.ServiceRadiusKm
               select l.LockerId;
    }

    private const double MaxLockerSearchRadiusKm = 50;

    private static PaginatedResult<CustomerLockerCatalogDto> LockerQueryError(string code, string message, params string[] fields) =>
        new() { Succeeded = false, StatusCode = HttpStatusCode.BadRequest, Message = message, Meta = new { code, fields } };

    public async Task<BaseResponse<CustomerLockerCatalogDto>> GetLockerAsync(Guid id)
    {
        var lockers = await _lockers.GetQueryableAsync();
        var merchants = await _merchants.GetQueryableAsync();
        var links = await _lockerMerchants.GetQueryableAsync();
        var query = from locker in lockers
                    where locker.Id == id && !locker.IsDeleted && locker.Status == LockerStatus.Active
                        && ServedLockerIds(lockers, links, merchants).Contains(locker.Id)
                    select new CustomerLockerCatalogDto
                    {
                        Id = locker.Id,
                        Code = locker.Code,
                        Name = locker.Name,
                        Address = locker.Address,
                        Ward = locker.Ward,
                        District = locker.District,
                        City = locker.City,
                        Latitude = locker.Latitude,
                        Longitude = locker.Longitude,
                        Description = locker.Description,
                        Images = locker.Images
                    };
        var dto = await AsyncExecuter.FirstOrDefaultAsync(query);
        if (dto == null)
            return NotFound<CustomerLockerCatalogDto>("Không tìm thấy tủ đang hoạt động.");

        var slots = await _slots.GetQueryableAsync();
        dto.Slots = await AsyncExecuter.ToListAsync(slots
            .Where(slot => slot.LockerId == id && !slot.IsDeleted)
            .OrderBy(slot => slot.SlotNumber)
            .ThenBy(slot => slot.Id)
            .Select(slot => new CustomerLockerSlotStatusDto
            {
                Id = slot.Id,
                SlotNumber = slot.SlotNumber,
                Size = slot.Size,
                Status = slot.Status
            }));
        dto.AvailableSlots = dto.Slots.Where(slot => slot.Status == LockerBoxStatus.Available)
            .Select(slot => new CustomerLockerSlotDto
            {
                Id = slot.Id,
                SlotNumber = slot.SlotNumber,
                Size = slot.Size
            }).ToList();
        dto.AvailableSlotCount = dto.AvailableSlots.Count;
        return Success(dto);
    }

    private static (int Page, int Take) NormalizePaging(int page, int take) =>
        (Math.Clamp(page, 1, 100_000), Math.Clamp(take, 1, 100));
}
