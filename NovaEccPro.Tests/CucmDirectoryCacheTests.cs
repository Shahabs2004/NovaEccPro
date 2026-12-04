using Xunit;
using NovaEccPro.Web;
using Moq;
using Microsoft.Extensions.Logging;
using System;
using System.Threading.Tasks;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies that a cache entry expires after the lifetime that belongs to its kind:
/// resolved names use CacheSeconds, negative entries use NegativeCacheSeconds.
/// </summary>
public class CucmDirectoryCacheTests
{
    [Fact]
    public async Task NegativeEntry_UsesNegativeCacheSeconds_NotCacheSeconds()
    {
        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());

        // A miss (no name) with a long positive lifetime and a short negative lifetime.
        cache.Set("300", null, "Axl", null, cacheSeconds: 300, negativeCacheSeconds: 1);
        // A resolved name with the same settings must keep the long positive lifetime.
        cache.Set("400", "Alice", "Axl", "Alice", cacheSeconds: 300, negativeCacheSeconds: 1);

        Assert.True(cache.TryGet("300", out var miss, out _));
        Assert.Null(miss);

        await Task.Delay(TimeSpan.FromMilliseconds(1500));

        Assert.False(cache.TryGet("300", out _, out _));
        Assert.True(cache.TryGet("400", out var name, out _));
        Assert.Equal("Alice", name);
    }
}
