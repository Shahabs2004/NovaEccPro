using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using NovaEccPro;
using NovaEccPro.Data;
using NovaEccPro.Web;

namespace NovaEccPro.Tests;

public sealed class EccTestHost : IAsyncDisposable
{
    private WebApplication? _app;
    private readonly List<HttpClient> _clients = new();

    public Uri Address { get; private set; } = new("http://127.0.0.1/");
    public SettingsStore Store { get; }
    public PortalKeyGate Gate { get; }

    private EccTestHost(SettingsStore store, PortalKeyGate gate)
    {
        Store = store;
        Gate = gate;
    }

    public static async Task<EccTestHost> StartAsync(Action<AppSettings>? configure = null, string? portalKeyHash = null)
    {
        var settings = new AppSettings();
        configure?.Invoke(settings);
        if (portalKeyHash is not null)
            settings.Security.PortalKeyHash = portalKeyHash;
        var store = new SettingsStore(settings);

        var loggerFactory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Warning));
        var logger = loggerFactory.CreateLogger("EccTestHost");

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton<ILoggerFactory>(loggerFactory);
        builder.Services.AddLogging();

        var dbMock = new Mock<Database>(store, Mock.Of<ILogger<Database>>());
        dbMock.Setup(d => d.GetStatusAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DbStatus(true, "ok", "15.0", DateTimeOffset.UtcNow));
        builder.Services.AddSingleton(dbMock.Object);

        var requestLog = new RequestLog();
        builder.Services.AddSingleton(requestLog);

        var runtime = new AppRuntime();
        builder.Services.AddSingleton(runtime);

        var refreshStatus = new CucmRefreshStatus();
        builder.Services.AddSingleton(refreshStatus);

        var axl = new Mock<CucmAxlClient>(Mock.Of<ILogger<CucmAxlClient>>());
        var uds = new Mock<CucmUdsClient>(Mock.Of<ILogger<CucmUdsClient>>());
        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        var resolver = new CucmCalledNameResolver(dbMock.Object, axl.Object, uds.Object, cache, Mock.Of<ILogger<CucmCalledNameResolver>>());
        var queue = new CalledNameResolutionQueue(Mock.Of<ILogger<CalledNameResolutionQueue>>(), new Mock<IServiceProvider>().Object);
        var ecc = new EccHandler(store, dbMock.Object, new CallRuleStore(dbMock.Object, Mock.Of<ILogger<CallRuleStore>>()),
            new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()),
            requestLog, resolver, queue, Mock.Of<ILogger<EccHandler>>());
        builder.Services.AddSingleton(new CallRuleStore(dbMock.Object, Mock.Of<ILogger<CallRuleStore>>()));
        builder.Services.AddSingleton(ecc);

        var gate = new PortalKeyGate(loggerFactory.CreateLogger<PortalKeyGate>());
        builder.Services.AddSingleton(gate);

        var app = builder.Build();
        app.Use(Program.RequireDashboardLoginAsync);
        app.Use(Program.RequireDashboardTokenAsync);
        ApiEndpoints.Map(app);

        var eccPath = string.IsNullOrWhiteSpace(settings.Http.EccPath) ? "/ecc" : settings.Http.EccPath.Trim();
        if (!eccPath.StartsWith('/')) eccPath = "/" + eccPath;
        eccPath = eccPath.TrimEnd('/');
        if (eccPath.Length > 0)
            app.MapMethods(eccPath, new[] { "GET", "POST", "HEAD" }, () => Results.Ok("ecc-ok"));

        await app.StartAsync();

        var host = new EccTestHost(store, gate);
        host._app = app;
        host.Address = new Uri(app.Urls.First());
        return host;
    }

    public HttpClient Client()
    {
        var c = new HttpClient { BaseAddress = Address };
        _clients.Add(c);
        return c;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var c in _clients) c.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
