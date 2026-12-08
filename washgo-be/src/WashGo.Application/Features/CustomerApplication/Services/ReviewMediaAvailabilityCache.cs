using Microsoft.Extensions.Caching.Memory;
using Volo.Abp.DependencyInjection;

namespace WashGo.Application.Features.CustomerApplication.Services;

public sealed class ReviewMediaAvailabilityCache : ISingletonDependency, IDisposable
{
    private readonly MemoryCache _results = new(new MemoryCacheOptions { SizeLimit = 2048 });
    private readonly SemaphoreSlim[] _refreshLocks =
        Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1)).ToArray();

    // Only the review list uses cached availability. Downloads still check current state.
    public async Task<bool> GetAsync(string key, Func<Task<bool>> check)
    {
        if (_results.TryGetValue(key, out bool available))
            return available;

        var hash = StringComparer.Ordinal.GetHashCode(key) & int.MaxValue;
        var refreshLock = _refreshLocks[hash % _refreshLocks.Length];
        await refreshLock.WaitAsync();
        try
        {
            if (_results.TryGetValue(key, out available))
                return available;

            available = await check();
            _results.Set(key, available, new MemoryCacheEntryOptions
            {
                Size = 1,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(available ? 60 : 15)
            });
            return available;
        }
        finally { refreshLock.Release(); }
    }

    public void Dispose()
    {
        _results.Dispose();
        foreach (var refreshLock in _refreshLocks)
            refreshLock.Dispose();
    }
}
