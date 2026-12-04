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
/// Helper to create a test SettingsStore that doesn't need mocking.
/// </summary>
public static class TestSettingsStoreFactory
{
    public static SettingsStore Create()
    {
        var settings = new AppSettings
        {
            Sql = new SqlSettings
            {
                Server = "localhost",
                Database = "PhoneBook",
                IntegratedSecurity = true
            }
        };
        return new SettingsStore(settings);
    }
}

/// <summary>
/// Verifies AXL name resolution for both linked and unlinked DNs.
/// Linked DN (enduser joined): returns firstname + lastname.
/// Unlinked DN (no enduser): falls back to alertingname / display / description.
/// </summary>
public class AxlNameResolutionTests
{
    private readonly Mock<CucmAxlClient> _axlMock;
    private readonly Mock<ILogger<CucmDirectoryCache>> _cacheLoggerMock;
    private readonly CucmDirectoryCache _cache;
    private readonly Mock<ILogger<CucmCalledNameResolver>> _resolverLoggerMock;

    public AxlNameResolutionTests()
    {
        _axlMock = new Mock<CucmAxlClient>(new Mock<ILogger<CucmAxlClient>>().Object);
        _cacheLoggerMock = new Mock<ILogger<CucmDirectoryCache>>();
        _cache = new CucmDirectoryCache(_cacheLoggerMock.Object);
        _resolverLoggerMock = new Mock<ILogger<CucmCalledNameResolver>>();
    }

    [Fact]
    public async Task AxlLinkedDn_ReturnsFirstLast_Name()
    {
        // Simulated AXL response for DN 400 linked to enduser Shahab Sadeghi.
        // Columns: dnorpattern, alertingname, alertingnameascii, description,
        //          display, displayascii, label, firstname, lastname
        var rows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "400",                      // dnorpattern
                "Sadeghi @ IT(400)",        // alertingname
                "Sadeghi @ IT(400)",        // alertingnameascii
                "IT extension 400",         // description
                "Shahab Sadeghi",           // display
                "Shahab Sadeghi",           // displayascii
                "",                         // label
                "Shahab",                   // firstname
                "Sadeghi"                   // lastname
            })
        };

        ConfigureAxlToReturn(rows);

        var settings = CreateSettings(axlEnabled: true);
        settings.NameFieldPriority = "FirstLast,AlertingName,Display,Description";
        settings.NameFormat = "{FirstName} {LastName}";

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(rows, settings);

        var resolver = CreateResolver();
        var result = await resolver.ResolveAsync(settings, "400", null, CancellationToken.None);

        Assert.Equal("Shahab Sadeghi", result.name);
        Assert.Equal("Axl", result.source);
    }

    [Fact]
    public async Task AxlUnlinkedDn_FallsBackToAlertingName()
    {
        // DN 500 with no linked enduser — firstname/lastname empty, alertingname present.
        var rows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "500",
                "Reception @ Floor1(500)", // alertingname
                "Reception @ Floor1(500)",
                "Front desk extension",
                "Reception",
                "Reception",
                "",
                "", // firstname empty (no linked user)
                ""  // lastname empty (no linked user)
            })
        };

        ConfigureAxlToReturn(rows);

        var settings = CreateSettings(axlEnabled: true);
        settings.NameFieldPriority = "FirstLast,AlertingName,Display,Description";
        settings.NameFormat = "{FirstName} {LastName}";

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(rows, settings);

        var resolver = CreateResolver();
        var result = await resolver.ResolveAsync(settings, "500", null, CancellationToken.None);

        Assert.Equal("Reception @ Floor1(500)", result.name);
        Assert.Equal("Axl", result.source);
    }

    [Fact]
    public async Task AxlUnlinkedDn_NoAlertingName_FallsBackToDisplay()
    {
        var rows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "600",
                "", // alertingname empty
                "",
                "Conference room",
                "Conference Room A",
                "Conference Room A",
                "",
                "",
                ""
            })
        };

        ConfigureAxlToReturn(rows);

        var settings = CreateSettings(axlEnabled: true);
        settings.NameFieldPriority = "FirstLast,AlertingName,Display,Description";

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(rows, settings);

        var resolver = CreateResolver();
        var result = await resolver.ResolveAsync(settings, "600", null, CancellationToken.None);

        Assert.Equal("Conference Room A", result.name);
    }

    [Fact]
    public async Task AxlUnlinkedDn_NoNameAtAll_ReturnsNull()
    {
        var rows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "700",
                "",
                "",
                "",
                "",
                "",
                "",
                "",
                ""
            })
        };

        ConfigureAxlToReturn(rows);

        var settings = CreateSettings(axlEnabled: true);
        settings.NameFieldPriority = "FirstLast,AlertingName,Display,Description";

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(rows, settings);

        var resolver = CreateResolver();
        var result = await resolver.ResolveAsync(settings, "700", null, CancellationToken.None);

        Assert.Null(result.name);
        Assert.Equal("Number", result.source);
        Assert.Equal("700", result.normalizedNumber);
    }

    [Fact]
    public async Task AxlLinkedDn_AlertingNamePresent_StillReturnsFirstLast()
    {
        // Even though alertingname is present, first+last wins when both are present.
        var rows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "400",
                "Sadeghi @ IT(400)",        // alertingname (present)
                "Sadeghi @ IT(400)",
                "IT extension 400",
                "Shahab Sadeghi",
                "Shahab Sadeghi",
                "",
                "Shahab",
                "Sadeghi"
            })
        };

        ConfigureAxlToReturn(rows);

        var settings = CreateSettings(axlEnabled: true);
        settings.NameFieldPriority = "FirstLast,AlertingName,Display,Description";

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(rows, settings);

        var resolver = CreateResolver();
        var result = await resolver.ResolveAsync(settings, "400", null, CancellationToken.None);

        // First+last wins over alertingname.
        Assert.Equal("Shahab Sadeghi", result.name);
    }

    [Fact]
    public async Task AxlNameFormat_CustomFormat()
    {
        var rows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "400",
                "",
                "",
                "",
                "",
                "",
                "",
                "Shahab",
                "Sadeghi"
            })
        };

        ConfigureAxlToReturn(rows);

        var settings = CreateSettings(axlEnabled: true);
        settings.NameFieldPriority = "FirstLast,AlertingName,Display,Description";
        settings.NameFormat = "Dr. {LastName}, {FirstName}";

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(rows, settings);

        var resolver = CreateResolver();
        var result = await resolver.ResolveAsync(settings, "400", null, CancellationToken.None);

        Assert.Equal("Dr. Sadeghi, Shahab", result.name);
    }

    [Fact]
    public async Task AxlEmptyFirstLast_FallsBackToAlertingName()
    {
        // firstname present but lastname empty → FirstLast returns null → falls to alertingname.
        var rows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "400",
                "Sadeghi @ IT(400)",
                "Sadeghi @ IT(400)",
                "IT extension 400",
                "Shahab Sadeghi",
                "Shahab Sadeghi",
                "",
                "Shahab", // firstname only
                ""         // lastname empty
            })
        };

        ConfigureAxlToReturn(rows);

        var settings = CreateSettings(axlEnabled: true);
        settings.NameFieldPriority = "FirstLast,AlertingName,Display,Description";

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(rows, settings);

        var resolver = CreateResolver();
        var result = await resolver.ResolveAsync(settings, "400", null, CancellationToken.None);

        Assert.Equal("Sadeghi @ IT(400)", result.name);
    }

    [Fact]
    public async Task AxlNameCleanupRegex_RemovesSuffix()
    {
        // DN 400 with alertingname "Sadeghi @ IT(400)" and cleanup regex \\s*@.*$
        // should return "Sadeghi" (raw name is "Sadeghi @ IT(400)").
        var rows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "400",
                "Sadeghi @ IT(400)",
                "Sadeghi @ IT(400)",
                "IT extension 400",
                "",
                "",
                "",
                "",
                ""
            })
        };

        ConfigureAxlToReturn(rows);

        var settings = CreateSettings(axlEnabled: true);
        settings.NameFieldPriority = "AlertingName";
        settings.NameCleanupRegex = @"\s*@.*$";
        settings.NameCleanupReplacement = string.Empty;

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(rows, settings);

        var resolver = CreateResolver();
        var result = await resolver.ResolveAsync(settings, "400", null, CancellationToken.None);

        Assert.Equal("Sadeghi", result.name);
        Assert.Equal("Sadeghi @ IT(400)", result.rawName);
    }

    [Fact]
    public async Task AxlNameCleanupRegex_EmptyRegex_NoCleanup()
    {
        // With no cleanup regex, the raw name is returned as-is.
        var rows = new List<CucmAxlClient.AxlRow>
        {
            new(new List<string>
            {
                "400",
                "Sadeghi @ IT(400)",
                "Sadeghi @ IT(400)",
                "IT extension 400",
                "",
                "",
                "",
                "",
                ""
            })
        };

        ConfigureAxlToReturn(rows);

        var settings = CreateSettings(axlEnabled: true);
        settings.NameFieldPriority = "AlertingName";
        settings.NameCleanupRegex = string.Empty;
        settings.NameCleanupReplacement = string.Empty;

        // The background refresh owns the AXL query; the resolver reads the loaded snapshot.
        _cache.LoadFromAxl(rows, settings);

        var resolver = CreateResolver();
        var result = await resolver.ResolveAsync(settings, "400", null, CancellationToken.None);

        Assert.Equal("Sadeghi @ IT(400)", result.name);
        Assert.Equal("Sadeghi @ IT(400)", result.rawName);
    }

    private void ConfigureAxlToReturn(IReadOnlyList<CucmAxlClient.AxlRow> rows)
    {
        _axlMock
            .Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rows);
    }

    private CucmSettings CreateSettings(bool axlEnabled = true)
    {
        return new CucmSettings
        {
            AxlEnabled = axlEnabled,
            AxlHost = "10.7.7.52",
            AxlPort = 8443,
            AxlVersion = "15.0",
            AxlUser = "axluser",
            AxlPassword = "axlpass",
            AxlTimeoutSeconds = 10,
            AxlQuery = CucmSettings.AxlDefaultQuery,
            AxlRefreshSeconds = 300,
            UdsEnabled = false,
            CacheSeconds = 300,
            NegativeCacheSeconds = 60,
            SourcePriority = "PhoneBook,Axl,Uds",
            NameFieldPriority = "FirstLast,AlertingName,Display,Description",
            NameFormat = "{FirstName} {LastName}",
            DidMappings = string.Empty
        };
    }

    private static SettingsStore CreateTestSettingsStore() => TestSettingsStoreFactory.Create();

    private CucmCalledNameResolver CreateResolver()
    {
        var databaseMock = new Mock<NovaEccPro.Data.Database>(
            CreateTestSettingsStore(),
            new Mock<ILogger<NovaEccPro.Data.Database>>().Object);
        databaseMock
            .Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValueTuple<string?, string?>(null, null));

        return new CucmCalledNameResolver(
            databaseMock.Object,
            _axlMock.Object,
            new Mock<CucmUdsClient>(new Mock<ILogger<CucmUdsClient>>().Object).Object,
            _cache,
            _resolverLoggerMock.Object);
    }
}
