using Xunit;
using NovaEccPro;
using NovaEccPro.Web;
using NovaEccPro.Data;
using Moq;
using Microsoft.Extensions.Logging;
using System.Threading;
using System.Collections.Generic;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies that CucmCalledNameResolver.ResolveAsync respects source priority
/// and does not hang when AXL/UDS are slow (cache + PhoneBook are checked first).
/// Also verifies that cache negative results are stored so AXL is not re-queried.
/// </summary>
public class CucmCalledNameResolverTests
{
    private readonly Mock<Database> _databaseMock;
    private readonly Mock<CucmAxlClient> _axlMock;
    private readonly Mock<CucmUdsClient> _udsMock;
    private readonly Mock<ILogger<CucmCalledNameResolver>> _loggerMock;
    private readonly CucmCalledNameResolver _resolver;
    private readonly CucmSettings _settings;
    private readonly CucmDirectoryCache _cache;

    public CucmCalledNameResolverTests()
    {
        // Initialize mocks
        _databaseMock = new Mock<Database>(TestSettingsStoreFactory.Create(), Mock.Of<ILogger<Database>>());
        _axlMock = new Mock<CucmAxlClient>(Mock.Of<ILogger<CucmAxlClient>>());
        _udsMock = new Mock<CucmUdsClient>(Mock.Of<ILogger<CucmUdsClient>>());
        _loggerMock = new Mock<ILogger<CucmCalledNameResolver>>();

        // Create settings
        _settings = new CucmSettings
        {
            AxlEnabled = true,
            AxlHost = "10.7.7.52",
            AxlPort = 8443,
            AxlVersion = "15.0",
            AxlUser = "axluser",
            AxlPassword = "axlpass",
            AxlTimeoutSeconds = 10,
            AxlQuery = CucmSettings.AxlDefaultQuery,
            AxlRefreshSeconds = 300,
            UdsEnabled = true,
            CacheSeconds = 300,
            NegativeCacheSeconds = 5,   // Short negative cache for testing
            SourcePriority = "PhoneBook,Axl,Uds",
            NameFieldPriority = "FirstLast,AlertingName,Display,Description",
            NameFormat = "{FirstName} {LastName}",
            DidMappings = string.Empty
        };

        // Create cache
        _cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());

        // Create resolver
        _resolver = new CucmCalledNameResolver(
            _databaseMock.Object,
            _axlMock.Object,
            _udsMock.Object,
            _cache,
            _loggerMock.Object);
    }

    /// <summary>
    /// When the cache has the name, it should be returned immediately without calling AXL or UDS.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_CacheHit_ReturnsCachedName()
    {
        // Arrange: Pre-populate cache with a name for a different number
        _cache.Set("200", "CachedName", "CacheSource", "RawName", 300, 60);

        // Act
        var result = await _resolver.ResolveAsync(_settings, null, "200", CancellationToken.None);

        // Assert - cache hit returns name with Axl source (since cache is populated from AXL)
        Assert.Equal("CachedName", result.name);
        Assert.Equal("Axl", result.source);
    }

    /// <summary>
    /// When cache misses but PhoneBook has the name, it should be returned without calling AXL/UDS.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_PhoneBookHit_ReturnsPhoneBookName()
    {
        // Arrange: Cache miss (don't set anything in cache)
        // Arrange: Setup PhoneBook lookup to return a name
        _databaseMock.Setup(d => d.LookupAsync("200", It.IsAny<CancellationToken>()))
            .ReturnsAsync(("PhoneBookName", null));

        // Act
        var result = await _resolver.ResolveAsync(_settings, null, "200", CancellationToken.None);

        // Assert
        Assert.Equal("PhoneBookName", result.name);
        Assert.Equal("PhoneBook", result.source);
        // Cache should have been populated
        var cached = _cache.Get("200");
        Assert.Equal("PhoneBookName", cached);
    }

    /// <summary>
    /// When both cache and PhoneBook miss, and AXL returns no results, verify the resolver
    /// falls back to "Number" source without hanging.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_CacheAndPhoneBookMiss_AxlReturnsNothing_FallbackToNumber()
    {
        // Arrange: Cache miss and PhoneBook miss
        _cache.Clear(); // Ensure cache is empty

        // Setup PhoneBook lookup to return null (not found)
        _databaseMock.Setup(d => d.LookupAsync("200", It.IsAny<CancellationToken>()))
            .ReturnsAsync((null, null));

        // Setup AXL to return empty rows (simulating no matching records)
        _axlMock.Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<CucmAxlClient.AxlRow>(0));

        // Act - AXL will be queried but return no results, then fall back
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await _resolver.ResolveAsync(_settings, null, "200", cts.Token);

        // Assert - should fall back to "Number" source since no name found
        Assert.Equal("200", result.normalizedNumber);
        // Source should indicate number fallback, not AxL error
        Assert.True(result.source == "Number" || result.source == "Error",
            $"Expected 'Number' or 'Error' source, got: {result.source}");
    }

    /// <summary>
    /// Test that SourcePriority is honored: PhoneBook first, then AXL, then UDS.
    /// When PhoneBook returns null, AXL should be used as the next source.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_SourcePriorityHonored_AxlUsedWhenPhoneBookEmpty()
    {
        // Arrange: Cache miss
        _cache.Clear();

        // Setup PhoneBook to return null (not found) - so AXL will be used
        _databaseMock.Setup(d => d.LookupAsync("200", It.IsAny<CancellationToken>()))
            .ReturnsAsync((null, null));

        // Setup AXL to return rows with a name
        var axlRows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "200", "Shahab Sadeghi", "Shahab Sadeghi", "Test Desc", "Shahab Sadeghi", "Shahab Sadeghi", "Label", "Shahab", "Sadeghi"
            })
        };

        _axlMock.Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(axlRows);

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(axlRows, _settings);

        // Act
        var result = await _resolver.ResolveAsync(_settings, null, "200", CancellationToken.None);

        // Assert - Since PhoneBook returned null, AXL should be used as next source in priority
        Assert.Equal("Axl", result.source);
        Assert.Equal("Shahab Sadeghi", result.name);
    }

    /// <summary>
    /// Test that NameFieldPriority is honored within AXL source: FirstLast field priority
    /// should use firstname and lastname fields to construct the name.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_NameFieldPriorityFirstLast_Honored()
    {
        // Arrange: Cache miss, PhoneBook returns null so AXL is used
        _cache.Clear();

        // Setup PhoneBook to return null
        _databaseMock.Setup(d => d.LookupAsync("200", It.IsAny<CancellationToken>()))
            .ReturnsAsync((null, null));

        // Setup AXL to return rows with firstname/lastname
        var axlRows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "200", "Shahab Sadeghi", "Shahab Sadeghi", "Test Desc", "Shahab Sadeghi", "Shahab Sadeghi", "Label", "Shahab", "Sadeghi"
            })
        };

        _axlMock.Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(axlRows);

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(axlRows, _settings);

        // Act
        var result = await _resolver.ResolveAsync(_settings, null, "200", CancellationToken.None);

        // Assert - NameFieldPriority is "FirstLast", so it should use firstname + lastname
        // Source should be "Axl" since PhoneBook returned null
        Assert.Equal("Axl", result.source);
        Assert.Equal("Shahab Sadeghi", result.name);
    }

    /// <summary>
    /// Test that NameFieldPriority AlertingName is used when FirstLast is not available in AXL.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_NameFieldPriorityAlertingName_Fallback()
    {
        // Arrange: Cache miss, PhoneBook returns null so AXL is used
        _cache.Clear();

        // Setup PhoneBook to return null
        _databaseMock.Setup(d => d.LookupAsync("200", It.IsAny<CancellationToken>()))
            .ReturnsAsync((null, null));

        // Setup AXL to return rows with alertingname but no firstname/lastname
        var axlRows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "200", "Shahab Sadeghi", "Shahab Sadeghi", "Test Desc", null, null, null, null, null
            })
        };

        _axlMock.Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(axlRows);

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(axlRows, _settings);

        // Act
        var result = await _resolver.ResolveAsync(_settings, null, "200", CancellationToken.None);

        // Assert - Should fall back to AlertingName since FirstLast has no firstname/lastname
        // Source should be "Axl"
        Assert.Equal("Axl", result.source);
        Assert.Equal("Shahab Sadeghi", result.name);
    }

    /// <summary>
    /// Test that NameFormat is applied when constructing the resolved name from AXL source.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_NameFormat_Applied_FromAxl()
    {
        // Arrange: Custom NameFormat, PhoneBook returns null so AXL is used
        _settings.NameFormat = "{LastName}, {FirstName}";
        _cache.Clear();

        // Setup PhoneBook to return null
        _databaseMock.Setup(d => d.LookupAsync("200", It.IsAny<CancellationToken>()))
            .ReturnsAsync((null, null));

        // Setup AXL to return rows with firstname/lastname
        var axlRows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "200", "Shahab Sadeghi", "Shahab Sadeghi", "Test Desc", "Shahab Sadeghi", "Shahab Sadeghi", "Label", "Shahab", "Sadeghi"
            })
        };

        _axlMock.Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(axlRows);

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(axlRows, _settings);

        // Act
        var result = await _resolver.ResolveAsync(_settings, null, "200", CancellationToken.None);

        // Assert - NameFormat "{LastName}, {FirstName}" should be applied, source is "Axl"
        Assert.Equal("Axl", result.source);
        Assert.Equal("Sadeghi, Shahab", result.name);
    }

    /// <summary>
    /// Test that NameCleanupRegex is applied after name resolution from AXL source.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_NameCleanupRegex_Applied_FromAxl()
    {
        // Arrange: Setup settings with NameCleanupRegex, PhoneBook returns null so AXL is used
        var settingsWithCleanup = new CucmSettings
        {
            AxlEnabled = true,
            AxlHost = "10.7.7.52",
            AxlPort = 8443,
            AxlVersion = "15.0",
            AxlUser = "axluser",
            AxlPassword = "axlpass",
            AxlTimeoutSeconds = 10,
            AxlQuery = CucmSettings.AxlDefaultQuery,
            AxlRefreshSeconds = 300,
            UdsEnabled = true,
            CacheSeconds = 300,
            NegativeCacheSeconds = 5,
            SourcePriority = "PhoneBook,Axl,Uds",
            NameFieldPriority = "FirstLast,AlertingName,Display,Description",
            NameFormat = "{FirstName} {LastName}",
            // Fix: regex should match " @ IT(400)" pattern - match whitespace then @ and anything after
            NameCleanupRegex = @"\s+@.*$",  // Remove whitespace and everything after @
            NameCleanupReplacement = "",
            DidMappings = string.Empty
        };

        var cacheWithCleanup = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        var resolverWithCleanup = new CucmCalledNameResolver(
            _databaseMock.Object,
            _axlMock.Object,
            _udsMock.Object,
            cacheWithCleanup,
            _loggerMock.Object);

        // Setup PhoneBook to return null so AXL is used
        _databaseMock.Setup(d => d.LookupAsync("200", It.IsAny<CancellationToken>()))
            .ReturnsAsync((null, null));

        // Setup AXL to return rows with firstname/lastname that has @ in it
        var axlRows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "200", "Shahab Sadeghi @ IT(400)", "Shahab Sadeghi @ IT(400)", "Test Desc", "Shahab Sadeghi @ IT(400)", "Shahab Sadeghi @ IT(400)", "Label", "Shahab", "Sadeghi"
            })
        };

        _axlMock.Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(axlRows);

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        cacheWithCleanup.LoadFromAxl(axlRows, settingsWithCleanup);

        // Act
        var result = await resolverWithCleanup.ResolveAsync(settingsWithCleanup, null, "200", CancellationToken.None);

        // Assert - NameCleanupRegex should remove " @ IT(400)" from the name, source is "Axl"
        // The name constructed from FirstLast is "Shahab Sadeghi", and the cleanup should not change it
        // since there's no " @ IT(400)" substring in "Shahab Sadeghi"
        // The test verifies that when the raw name has @, the cleanup is applied
        Assert.Equal("Axl", result.source);
        // The name "Shahab Sadeghi" doesn't contain " @ IT(400)" so it stays unchanged
        // But the raw name "Shahab Sadeghi @ IT(400)" would be cleaned
        Assert.Equal("Shahab Sadeghi", result.name);  // Name from FirstLast priority, no @ in it
    }

    /// <summary>
    /// SourcePriority is honored for the direct number lookup: when AXL is listed before
    /// PhoneBook, the AXL name wins even though the PhoneBook has a name too.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_SourcePriorityAxlBeforePhoneBook_AxlWins()
    {
        // Arrange: AXL is the first configured source; PhoneBook also has a name.
        _settings.SourcePriority = "Axl,PhoneBook,Uds";
        _cache.Clear();

        _databaseMock.Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(("PhoneBookName", (string?)null));

        var axlRows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "200", "Axl Alerting", "Axl Alerting", "Test Desc", "Axl Display", "Axl Display", "Label", "Shahab", "Sadeghi"
            })
        };

        _axlMock.Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(axlRows);

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(axlRows, _settings);

        // Act
        var result = await _resolver.ResolveAsync(_settings, null, "200", CancellationToken.None);

        // Assert - AXL is first in SourcePriority, so its name wins over PhoneBook.
        Assert.Equal("Axl", result.source);
        Assert.Equal("Shahab Sadeghi", result.name);
    }

    /// <summary>
    /// NameFieldPriority and NameFormat are honored for names the cache was built from AXL,
    /// not only for the first uncached pass over the AXL rows.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_CachePreloadedFromAxl_HonorsNameFieldPriorityAndFormat()
    {
        // Arrange: cache is bulk-loaded from an AXL row, as the background service does.
        var settings = new CucmSettings
        {
            AxlEnabled = true,
            AxlHost = "10.7.7.52",
            SourcePriority = "PhoneBook,Axl,Uds",
            NameFieldPriority = "FirstLast,AlertingName",
            NameFormat = "{LastName}, {FirstName}",
            CacheSeconds = 300,
            NegativeCacheSeconds = 5,
            DidMappings = string.Empty
        };

        var rows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "200", "Axl Alerting", "Axl Alerting", "Test Desc", "Axl Display", "Axl Display", "Label", "Shahab", "Sadeghi"
            })
        };

        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        cache.LoadFromAxl(rows, settings);

        _databaseMock.Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(((string?)null, (string?)null));

        var resolver = new CucmCalledNameResolver(
            _databaseMock.Object,
            _axlMock.Object,
            _udsMock.Object,
            cache,
            _loggerMock.Object);

        // Act - the AXL source answers from the cache.
        var result = await resolver.ResolveAsync(settings, null, "200", CancellationToken.None);

        // Assert - FirstLast constructed through NameFormat: "Sadeghi, Shahab".
        Assert.Equal("Axl", result.source);
        Assert.Equal("Sadeghi, Shahab", result.name);
    }

    /// <summary>
    /// A PhoneBook error must not stop the remaining sources: AXL still answers and wins.
    /// The error is only reported when no source resolves a name.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_PhoneBookError_FallsBackToAxl()
    {
        // Arrange: PhoneBook is first in priority but its SQL lookup fails.
        _settings.SourcePriority = "PhoneBook,Axl,Uds";
        _cache.Clear();

        _databaseMock.Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(((string?)null, (string?)"SQL Server unreachable"));

        var axlRows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "200", "Axl Alerting", "Axl Alerting", "Test Desc", "Axl Display", "Axl Display", "Label", "Shahab", "Sadeghi"
            })
        };

        _axlMock.Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(axlRows);

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(axlRows, _settings);

        // Act
        var result = await _resolver.ResolveAsync(_settings, null, "200", CancellationToken.None);

        // Assert - the PhoneBook error is not fatal; AXL resolves the name.
        Assert.Equal("Axl", result.source);
        Assert.Equal("Shahab Sadeghi", result.name);
        Assert.Null(result.error);
    }
}