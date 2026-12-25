using Xunit;
using NovaEccPro;
using NovaEccPro.Data;
using NovaEccPro.Web;
using Moq;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies that a cache entry expires after the lifetime that belongs to its kind:
/// resolved names use CacheSeconds, negative entries use NegativeCacheSeconds.
/// Also verifies that the AXL directory snapshot does not expire by time at all.
/// </summary>
public class CucmDirectoryCacheTests
{
    /// <summary>A clock the test moves by hand, so no wait is needed to cross a TTL.</summary>
    private sealed class FakeClock
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public DateTimeOffset Read() => Now;
    }

    private static CucmSettings Settings() => new()
    {
        AxlEnabled = true,
        AxlHost = "cucm.example",
        AxlQuery = CucmSettings.AxlDefaultQuery,
        SourcePriority = "Axl,PhoneBook",
        NameFieldPriority = "FirstLast,AlertingName,Display,Description",
        NameFormat = "{FirstName} {LastName}",
        CacheSeconds = 300,
        AxlRefreshSeconds = 300,
        NegativeCacheSeconds = 60
    };

    private static CucmAxlClient.AxlRow Row(string dn, string first, string last) =>
        new(new List<string> { dn, "", "", "", "", "", "", first, last });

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

    [Fact]
    public void AxlSnapshot_StillResolvesAfterCacheSeconds()
    {
        var clock = new FakeClock();
        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>(), clock.Read);
        var settings = Settings();

        cache.LoadFromAxl(new[] { Row("400", "Shahab", "Sadeghi") }, settings);

        // CacheSeconds and AxlRefreshSeconds are both 300, so a refresh may come late.
        clock.Now = clock.Now.AddSeconds(settings.CacheSeconds + 1);
        Assert.True(cache.TryGet("400", out var name, out var source));
        Assert.Equal("Shahab Sadeghi", name);
        Assert.Equal("Axl", source);

        // Days past many refresh intervals the snapshot still answers.
        clock.Now = clock.Now.AddDays(7);
        Assert.Equal("Shahab Sadeghi", cache.Get("400"));
        Assert.Equal("Shahab Sadeghi", cache.GetRawName("400"));
    }

    [Fact]
    public async Task AxlSnapshot_StillResolvesAfterAFailedRefresh()
    {
        var clock = new FakeClock();
        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>(), clock.Read);
        var settings = Settings();

        cache.LoadFromAxl(new[] { Row("400", "Shahab", "Sadeghi") }, settings);

        var axl = new Mock<CucmAxlClient>(Mock.Of<ILogger<CucmAxlClient>>());
        axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AxlQueryResult(null, null, null, "0 rows"));

        var database = new Mock<Database>(TestSettingsStoreFactory.Create(), Mock.Of<ILogger<Database>>());
        var resolver = new CucmCalledNameResolver(
            database.Object,
            axl.Object,
            new Mock<CucmUdsClient>(Mock.Of<ILogger<CucmUdsClient>>()).Object,
            cache,
            Mock.Of<ILogger<CucmCalledNameResolver>>());

        clock.Now = clock.Now.AddSeconds(settings.CacheSeconds + 1);
        var refresh = await resolver.RefreshDirectoryAsync(settings, CancellationToken.None);
        Assert.False(refresh.Ok);

        clock.Now = clock.Now.AddSeconds(settings.AxlRefreshSeconds + 1);
        Assert.Equal("Shahab Sadeghi", cache.Get("400"));
    }

    [Fact]
    public void UdsEntry_StillExpiresAfterCacheSeconds()
    {
        var clock = new FakeClock();
        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>(), clock.Read);

        cache.Set("500", "Uds Name", "Uds", "Uds Name", cacheSeconds: 300, negativeCacheSeconds: 60);
        Assert.Equal("Uds Name", cache.Get("500"));

        clock.Now = clock.Now.AddSeconds(301);

        Assert.False(cache.TryGet("500", out _, out _));
        Assert.Null(cache.GetRawName("500"));
    }

    [Fact]
    public void LoadFromAxl_SetsHasSnapshot_ClearResetsIt()
    {
        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        var settings = Settings();

        Assert.False(cache.HasSnapshot);

        cache.LoadFromAxl(new[] { Row("400", "Sara", "Ahmadi") }, settings);
        Assert.True(cache.HasSnapshot);

        // Only a successful snapshot replaces the state; an empty refresh keeps it.
        cache.LoadFromAxl(new List<CucmAxlClient.AxlRow>(), settings);
        Assert.True(cache.HasSnapshot);

        cache.Clear();
        Assert.False(cache.HasSnapshot);
    }

    [Fact]
    public void UdsWrite_DoesNotReplaceAnAxlSnapshotName()
    {
        var clock = new FakeClock();
        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>(), clock.Read);
        var settings = Settings();

        cache.LoadFromAxl(new[] { Row("400", "Shahab", "Sadeghi") }, settings);
        cache.Set("400", "Wrong Name", "Uds", "Wrong Name", cacheSeconds: 300, negativeCacheSeconds: 60);

        Assert.True(cache.TryGet("400", out var name, out var source));
        Assert.Equal("Shahab Sadeghi", name);
        Assert.Equal("Axl", source);
    }
}
