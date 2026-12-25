using Xunit;
using NovaEccPro;
using NovaEccPro.Data;
using NovaEccPro.Web;
using Moq;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NovaEccPro.Tests;

/// <summary>
/// AXL may only be queried by the background refresh and the Refresh button. Lookups read the
/// in-memory directory snapshot, which is replaced atomically by a successful refresh.
/// </summary>
public class CucmDirectoryRefreshTests
{
    private static CucmSettings Settings() => new()
    {
        AxlEnabled = true,
        AxlHost = "cucm.example",
        AxlQuery = CucmSettings.AxlDefaultQuery,
        UdsEnabled = false,
        SourcePriority = "Axl,PhoneBook",
        NameFieldPriority = "FirstLast,AlertingName,Display,Description",
        NameFormat = "{FirstName} {LastName}",
        CacheSeconds = 300,
        NegativeCacheSeconds = 60
    };

    private static CucmAxlClient.AxlRow Row(string dn, string alerting, string first, string last) =>
        new(new List<string> { dn, alerting, alerting, "", "", "", "", first, last });

    private static (CucmCalledNameResolver Resolver, Mock<CucmAxlClient> Axl, CucmDirectoryCache Cache) Create()
    {
        var axl = new Mock<CucmAxlClient>(Mock.Of<ILogger<CucmAxlClient>>());
        axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AxlQueryResult(null, null, null, "0 rows"));

        var database = new Mock<Database>(TestSettingsStoreFactory.Create(), Mock.Of<ILogger<Database>>());
        database.Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(((string?)null, (string?)null));

        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        var resolver = new CucmCalledNameResolver(
            database.Object,
            axl.Object,
            new Mock<CucmUdsClient>(Mock.Of<ILogger<CucmUdsClient>>()).Object,
            cache,
            Mock.Of<ILogger<CucmCalledNameResolver>>());

        return (resolver, axl, cache);
    }

    [Fact]
    public async Task Lookups_OfUnknownNumbers_NeverCallAxl()
    {
        var (resolver, axl, _) = Create();
        var settings = Settings();

        for (var i = 0; i < 100; i++)
        {
            var result = await resolver.ResolveAsync(settings, null, $"555{i:D4}", CancellationToken.None);
            Assert.Equal("Number", result.source);
        }

        axl.Verify(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()), Times.Never);
        axl.Verify(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void LoadFromAxl_ReplacesSnapshot_SoStaleNumbersDisappear()
    {
        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        var settings = Settings();

        cache.LoadFromAxl(new[] { Row("400", "Old", "Shahab", "Sadeghi") }, settings);
        Assert.Equal("Shahab Sadeghi", cache.Get("400"));

        cache.LoadFromAxl(new[] { Row("500", "New", "Ali", "Rezaei") }, settings);

        Assert.Null(cache.Get("400"));
        Assert.Equal("Ali Rezaei", cache.Get("500"));
    }

    [Fact]
    public void LoadFromAxl_EmptyRefresh_KeepsPreviousSnapshot()
    {
        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        var settings = Settings();

        cache.LoadFromAxl(new[] { Row("400", "Old", "Shahab", "Sadeghi") }, settings);
        cache.LoadFromAxl(new List<CucmAxlClient.AxlRow>(), settings);

        Assert.Equal("Shahab Sadeghi", cache.Get("400"));
    }

    [Fact]
    public void LoadFromAxl_SharedLine_PicksTheSameNameForEitherRowOrder()
    {
        var settings = Settings();
        var shahab = Row("400", "Sadeghi @ IT", "Shahab", "Sadeghi");
        var ali = Row("400", "Rezaei @ IT", "Ali", "Rezaei");

        var first = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        first.LoadFromAxl(new[] { shahab, ali }, settings);

        var second = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        second.LoadFromAxl(new[] { ali, shahab }, settings);

        Assert.Equal("Ali Rezaei", first.Get("400"));
        Assert.Equal(first.Get("400"), second.Get("400"));
    }

    [Fact]
    public async Task RefreshDirectoryAsync_FailedQuery_KeepsTheSnapshot()
    {
        var (resolver, axl, cache) = Create();
        var settings = Settings();

        cache.LoadFromAxl(new[] { Row("400", "Old", "Shahab", "Sadeghi") }, settings);
        axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AxlQueryResult(null, null, null, "0 rows"));

        var result = await resolver.RefreshDirectoryAsync(settings, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal("Shahab Sadeghi", cache.Get("400"));
    }

    [Fact]
    public async Task RefreshDirectoryAsync_Success_ReplacesTheSnapshot()
    {
        var (resolver, axl, cache) = Create();
        var settings = Settings();

        axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AxlQueryResult(new[] { Row("700", "New", "Sara", "Ahmadi") }, 200, null, null));

        var result = await resolver.RefreshDirectoryAsync(settings, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(1, result.Rows);
        Assert.Equal("Sara Ahmadi", cache.Get("700"));
    }
}
