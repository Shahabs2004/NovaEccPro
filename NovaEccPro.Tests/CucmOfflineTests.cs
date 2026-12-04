using Xunit;
using NovaEccPro;
using NovaEccPro.Web;
using Moq;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies that when AXL, UDS or SQL are unavailable, call handling still works
/// with the existing fallback behavior (the call gets Permit with no name, or the
/// caller name from SQL if available).
/// </summary>
public class CucmOfflineTests
{
    [Fact]
    public async Task AxlUnavailable_CallStillWorks_WithSqlCallerName()
    {
        // AXL returns null (unavailable), but SQL has the caller name.
        var axlMock = new Mock<CucmAxlClient>(new Mock<ILogger<CucmAxlClient>>().Object);
        axlMock
            .Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<CucmAxlClient.AxlRow>?)null);

        var cacheLoggerMock = new Mock<ILogger<CucmDirectoryCache>>();
        var cache = new CucmDirectoryCache(cacheLoggerMock.Object);

        var resolverLoggerMock = new Mock<ILogger<CucmCalledNameResolver>>();
        var databaseMock = new Mock<NovaEccPro.Data.Database>(
            TestSettingsStoreFactory.Create(),
            new Mock<ILogger<NovaEccPro.Data.Database>>().Object);
        databaseMock
            .Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValueTuple<string?, string?>("Shahab Sadeghi", null));

        var resolver = new CucmCalledNameResolver(
            databaseMock.Object,
            axlMock.Object,
            new Mock<CucmUdsClient>(new Mock<ILogger<CucmUdsClient>>().Object).Object,
            cache,
            resolverLoggerMock.Object);

        var settings = new CucmSettings
        {
            AxlEnabled = true,
            AxlHost = "10.7.7.52",
            AxlPort = 8443,
            AxlUser = "axluser",
            AxlPassword = "axlpass",
            AxlTimeoutSeconds = 10,
            AxlQuery = CucmSettings.AxlDefaultQuery,
            UdsEnabled = false,
            SourcePriority = "PhoneBook,Axl,Uds",
            CacheSeconds = 300,
            NegativeCacheSeconds = 60
        };

        var result = await resolver.ResolveAsync(settings, "400", "9121234567", CancellationToken.None);

        // Caller name from SQL should still work.
        Assert.Equal("Shahab Sadeghi", result.name);
        Assert.Equal("PhoneBook", result.source);
    }

    [Fact]
    public async Task UdsUnavailable_CallStillWorks_WithAxlName()
    {
        var axlRows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "400", "Sadeghi @ IT(400)", "Sadeghi @ IT(400)", "IT extension",
                "Shahab Sadeghi", "Shahab Sadeghi", "", "Shahab", "Sadeghi"
            })
        };

        var axlMock = new Mock<CucmAxlClient>(new Mock<ILogger<CucmAxlClient>>().Object);
        axlMock
            .Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(axlRows);

        var cacheLoggerMock = new Mock<ILogger<CucmDirectoryCache>>();
        var cache = new CucmDirectoryCache(cacheLoggerMock.Object);

        var resolverLoggerMock = new Mock<ILogger<CucmCalledNameResolver>>();

        var databaseMock = new Mock<NovaEccPro.Data.Database>(
            TestSettingsStoreFactory.Create(),
            new Mock<ILogger<NovaEccPro.Data.Database>>().Object);
        databaseMock
            .Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValueTuple<string?, string?>(null, null));

        var udsMock = new Mock<CucmUdsClient>(new Mock<ILogger<CucmUdsClient>>().Object);
        udsMock
            .Setup(u => u.ResolveAsync(It.IsAny<CucmSettings>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        var resolver = new CucmCalledNameResolver(
            databaseMock.Object,
            axlMock.Object,
            udsMock.Object,
            cache,
            resolverLoggerMock.Object);

        var settings = new CucmSettings
        {
            AxlEnabled = true,
            AxlHost = "10.7.7.52",
            AxlPort = 8443,
            AxlUser = "axluser",
            AxlPassword = "axlpass",
            AxlTimeoutSeconds = 10,
            AxlQuery = CucmSettings.AxlDefaultQuery,
            UdsEnabled = true,
            UdsHost = "10.7.7.52",
            UdsUser = "udsuser",
            UdsPassword = "udspass",
            UdsTimeoutSeconds = 10,
            SourcePriority = "PhoneBook,Axl,Uds",
            CacheSeconds = 300,
            NegativeCacheSeconds = 60,
            NameFieldPriority = "FirstLast,AlertingName,Display,Description"
        };

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        cache.LoadFromAxl(axlRows, settings);

        var result = await resolver.ResolveAsync(settings, "400", "9121234567", CancellationToken.None);

        // AXL should return first+last even though UDS is unavailable.
        Assert.Equal("Shahab Sadeghi", result.name);
        Assert.Equal("Axl", result.source);
    }

    [Fact]
    public async Task AllSourcesUnavailable_CallStillWorks_ReturnsNumber()
    {
        var axlMock = new Mock<CucmAxlClient>(new Mock<ILogger<CucmAxlClient>>().Object);
        axlMock
            .Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<CucmAxlClient.AxlRow>?)null);

        var cacheLoggerMock = new Mock<ILogger<CucmDirectoryCache>>();
        var cache = new CucmDirectoryCache(cacheLoggerMock.Object);

        var resolverLoggerMock = new Mock<ILogger<CucmCalledNameResolver>>();

        var databaseMock = new Mock<NovaEccPro.Data.Database>(
            TestSettingsStoreFactory.Create(),
            new Mock<ILogger<NovaEccPro.Data.Database>>().Object);
        databaseMock
            .Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValueTuple<string?, string?>(null, null));

        var udsMock = new Mock<CucmUdsClient>(new Mock<ILogger<CucmUdsClient>>().Object);
        udsMock
            .Setup(u => u.ResolveAsync(It.IsAny<CucmSettings>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        var resolver = new CucmCalledNameResolver(
            databaseMock.Object,
            axlMock.Object,
            udsMock.Object,
            cache,
            resolverLoggerMock.Object);

        var settings = new CucmSettings
        {
            AxlEnabled = true,
            AxlHost = "10.7.7.52",
            AxlPort = 8443,
            AxlUser = "axluser",
            AxlPassword = "axlpass",
            AxlTimeoutSeconds = 10,
            AxlQuery = CucmSettings.AxlDefaultQuery,
            UdsEnabled = true,
            UdsHost = "10.7.7.52",
            UdsUser = "udsuser",
            UdsPassword = "udspass",
            UdsTimeoutSeconds = 10,
            SourcePriority = "PhoneBook,Axl,Uds",
            CacheSeconds = 300,
            NegativeCacheSeconds = 60
        };

        var result = await resolver.ResolveAsync(settings, null, "9121234567", CancellationToken.None);

        // All sources unavailable — returns the normalized caller number.
        Assert.Null(result.name);
        Assert.Equal("Number", result.source);
        Assert.Equal("9121234567", result.normalizedNumber);
    }

    [Fact]
    public async Task CalledNameResolutionQueue_Enqueue_WorksWhenQueueIsNotFull()
    {
        var servicesMock = new Mock<IServiceProvider>();
        var loggerMock = new Mock<ILogger<CalledNameResolutionQueue>>();
        var queue = new CalledNameResolutionQueue(loggerMock.Object, servicesMock.Object);

        var settings = new CucmSettings
        {
            AxlEnabled = true,
            AxlHost = "10.7.7.52",
            UdsEnabled = false,
            SourcePriority = "PhoneBook,Axl,Uds",
            CacheSeconds = 300,
            NegativeCacheSeconds = 60
        };

        var result = queue.Enqueue(1, "400", "9121234567", settings);

        Assert.True(result);
    }

    [Fact]
    public async Task CalledNameResolutionQueue_Enqueue_FailsWhenQueueIsFull()
    {
        var servicesMock = new Mock<IServiceProvider>();
        var loggerMock = new Mock<ILogger<CalledNameResolutionQueue>>();
        var queue = new CalledNameResolutionQueue(loggerMock.Object, servicesMock.Object);

        var settings = new CucmSettings
        {
            AxlEnabled = true,
            AxlHost = "10.7.7.52",
            UdsEnabled = false,
            SourcePriority = "PhoneBook,Axl,Uds",
            CacheSeconds = 300,
            NegativeCacheSeconds = 60
        };

        // Fill the queue to capacity.
        for (int i = 0; i < CalledNameResolutionQueue.MaxQueueSize; i++)
        {
            queue.Enqueue(i, "400", "9121234567", settings);
        }

        var result = queue.Enqueue(999, "400", "9121234567", settings);

        Assert.False(result);
    }
}
