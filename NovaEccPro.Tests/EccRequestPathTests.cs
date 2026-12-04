using Xunit;
using NovaEccPro;
using NovaEccPro.Data;
using NovaEccPro.Web;
using Moq;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NovaEccPro.Tests;

/// <summary>
/// The CUCM request path may read only in-memory caches and the PhoneBook. AXL/UDS that never
/// answer must not delay the decision, and cached AXL/UDS caller names reach the phone only when
/// the "send AXL/UDS names to phones" option is on.
/// </summary>
public class EccRequestPathTests
{
    private sealed class Harness
    {
        public AppSettings Settings = null!;
        public SettingsStore Store = null!;
        public Mock<Database> Database = null!;
        public CucmDirectoryCache Cache = null!;
        public Mock<CucmAxlClient> Axl = null!;
        public Mock<CucmUdsClient> Uds = null!;
        public CucmCalledNameResolver Resolver = null!;
        public RequestLog Log = null!;
        public EccHandler Handler = null!;
    }

    private static Harness Create(
        bool axlEnabled = true,
        bool udsEnabled = true,
        bool sendCucmNames = false,
        string sourcePriority = "PhoneBook,Axl,Uds")
    {
        var settings = new AppSettings();
        settings.Lookup.CacheSeconds = 0; // keep the PhoneBook memory cache out of the way
        settings.Cucm.AxlEnabled = axlEnabled;
        settings.Cucm.AxlHost = "cucm.example";
        settings.Cucm.AxlQuery = CucmSettings.AxlDefaultQuery;
        settings.Cucm.UdsEnabled = udsEnabled;
        settings.Cucm.UdsHost = "cucm.example";
        settings.Cucm.SourcePriority = sourcePriority;
        settings.Cucm.SendCalledNameToPhone = sendCucmNames;

        var store = new SettingsStore(settings);

        var database = new Mock<Database>(TestSettingsStoreFactory.Create(), Mock.Of<ILogger<Database>>());
        database.Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(((string?)null, (string?)null));

        // These never complete: any request-path call would hang the decision.
        var axl = new Mock<CucmAxlClient>(Mock.Of<ILogger<CucmAxlClient>>());
        axl.Setup(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .Returns(() => new TaskCompletionSource<IReadOnlyList<CucmAxlClient.AxlRow>?>().Task);

        var uds = new Mock<CucmUdsClient>(Mock.Of<ILogger<CucmUdsClient>>());
        uds.Setup(u => u.ResolveAsync(It.IsAny<CucmSettings>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() => new TaskCompletionSource<string?>().Task);

        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        var resolver = new CucmCalledNameResolver(
            database.Object, axl.Object, uds.Object, cache, Mock.Of<ILogger<CucmCalledNameResolver>>());

        var log = new RequestLog();
        var queue = new CalledNameResolutionQueue(
            Mock.Of<ILogger<CalledNameResolutionQueue>>(), Mock.Of<IServiceProvider>());

        var handler = new EccHandler(
            store,
            database.Object,
            new CallRuleStore(database.Object, Mock.Of<ILogger<CallRuleStore>>()),
            new MemoryCache(new MemoryCacheOptions()),
            log,
            resolver,
            queue,
            Mock.Of<ILogger<EccHandler>>());

        return new Harness
        {
            Settings = settings,
            Store = store,
            Database = database,
            Cache = cache,
            Axl = axl,
            Uds = uds,
            Resolver = resolver,
            Log = log,
            Handler = handler
        };
    }

    [Fact]
    public async Task DecideAsync_AxlAndUdsNeverAnswer_DoesNotDelayTheDecision()
    {
        var h = Create();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var decide = h.Handler.DecideAsync("4001", "4002", cts.Token);
        var finished = await Task.WhenAny(decide, Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None));

        Assert.Same(decide, finished);

        var result = await decide;
        Assert.Equal("Permit", result.Decision);
        Assert.Null(result.Name);

        h.Axl.Verify(a => a.QueryAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Uds.Verify(u => u.ResolveAsync(It.IsAny<CucmSettings>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DecideAsync_OptionOff_DoesNotSendCachedAxlCallerName()
    {
        var h = Create(sendCucmNames: false);
        h.Cache.Set("4001", "Axl Caller", "Axl", "Axl Caller", 300, 60);

        var result = await h.Handler.DecideAsync("4001", "4002", CancellationToken.None);

        Assert.Null(result.Name);
        Assert.False(result.FromCache);
    }

    [Fact]
    public async Task DecideAsync_OptionOff_StillSendsPhoneBookCallerName()
    {
        var h = Create(sendCucmNames: false);
        h.Cache.Set("4001", "Axl Caller", "Axl", "Axl Caller", 300, 60);
        h.Database.Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(("PhoneBook Caller", (string?)null));

        var result = await h.Handler.DecideAsync("4001", "4002", CancellationToken.None);

        Assert.Equal("PhoneBook Caller", result.Name);
    }

    [Fact]
    public async Task DecideAsync_OptionOn_SendsCachedAxlNamePerSourcePriority()
    {
        var h = Create(sendCucmNames: true, sourcePriority: "Axl,PhoneBook,Uds");
        h.Cache.Set("4001", "Axl Caller", "Axl", "Axl Caller", 300, 60);
        h.Database.Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(("PhoneBook Caller", (string?)null));

        var result = await h.Handler.DecideAsync("4001", "4002", CancellationToken.None);

        Assert.Equal("Axl Caller", result.Name);
        Assert.True(result.FromCache);
        Assert.Contains("Axl Caller", result.ResponseXml);
    }

    [Fact]
    public async Task BackgroundQueue_CallerItem_UpdatesTheRecordName()
    {
        var h = Create(axlEnabled: true, udsEnabled: true);
        h.Database.Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(("Resolved Caller", (string?)null));

        var services = new Mock<IServiceProvider>();
        services.Setup(s => s.GetService(typeof(CucmCalledNameResolver))).Returns(h.Resolver);
        services.Setup(s => s.GetService(typeof(RequestLog))).Returns(h.Log);

        var queue = new CalledNameResolutionQueue(Mock.Of<ILogger<CalledNameResolutionQueue>>(), services.Object);

        var record = h.Log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "4001", "4002", null, null, null, null,
            "Permit", "continue", null, false, 1, "127.0.0.1", 200, null, "", ""));

        Assert.True(queue.EnqueueCaller(record.Id, "4001", h.Settings.Cucm));
        await queue.ProcessNextAsync(CancellationToken.None);

        var stored = Assert.Single(h.Log.Snapshot());
        Assert.Equal("Resolved Caller", stored.Name);
        Assert.Equal(record.Id, stored.Id);
    }
}
