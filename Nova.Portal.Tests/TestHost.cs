using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Nova.Portal.Tests;

/// <summary>The real portal on a real local port, with Windows sign-in replaced by the test handler.</summary>
public sealed class TestHost : IAsyncDisposable
{
    private sealed class AddressBox
    {
        public IPAddress Remote = IPAddress.Loopback;
        public IPAddress Local = IPAddress.Loopback;
    }

    private readonly AddressBox _addresses = new();
    private readonly List<HttpClient> _clients = new();
    private WebApplication? _app;

    public string Folder { get; }
    public PortalSettingsStore Settings { get; }
    public PortalSessions Sessions { get; }
    public PortalAuditService Audit { get; }
    public FakeGroupResolver Groups { get; }
    public ManualClock Clock { get; }
    public EccKeyStore KeyStore { get; set; } = null!;
    public CdrKeyStore CdrKeyStore { get; set; } = null!;
    public HttpMessageInvoker? ProxyInvoker { get; private set; }
    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    /// <summary>The address the server believes the next request came from.</summary>
    public IPAddress Remote
    {
        get => _addresses.Remote;
        set => _addresses.Remote = value;
    }

    /// <summary>The address the next connection was made to.</summary>
    public IPAddress Local
    {
        get => _addresses.Local;
        set => _addresses.Local = value;
    }

    private TestHost(string folder, PortalSettingsStore settings, PortalSessions sessions,
        PortalAuditService audit, FakeGroupResolver groups, ManualClock clock)
    {
        Folder = folder;
        Settings = settings;
        Sessions = sessions;
        Audit = audit;
        Groups = groups;
        Clock = clock;
    }

    public static async Task<TestHost> StartAsync(Action<PortalSettings>? configure = null,
        Action<FakeGroupResolver>? groups = null, TimeSpan? eccTimeout = null,
        Func<HttpMessageInvoker>? eccProxyInvokerFactory = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "novaportal-web-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var store = new PortalSettingsStore(folder);
        if (configure is not null)
        {
            var settings = store.Current;
            configure(settings);
            store.Save(settings);
        }

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services
            .AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });

        var clock = new ManualClock();
        var sessions = new PortalSessions(clock);
        var audit = new PortalAuditService(folder, clock);
        var resolver = new FakeGroupResolver();
        groups?.Invoke(resolver);
        var keyStore = new EccKeyStore(folder);
        var cdrKeyStore = new CdrKeyStore(folder);

        var host = new TestHost(folder, store, sessions, audit, resolver, clock);
        host.KeyStore = keyStore;
        host.CdrKeyStore = cdrKeyStore;

        Func<HttpMessageInvoker> invokerFactory;
        if (eccProxyInvokerFactory is not null)
        {
            invokerFactory = eccProxyInvokerFactory;
        }
        else
        {
            var created = EccProxy.CreateInvoker();
            host.ProxyInvoker = created;
            invokerFactory = () => created;
        }
        PortalApi.Configure(builder, new PortalServices(store, sessions, audit, clock, resolver,
            keyStore, TestAuthHandler.SchemeName, _ => new PortalAddresses(host.Remote, host.Local), eccTimeout, invokerFactory,
            cdrKeyStore));

        var app = builder.Build();
        PortalApi.Map(app);
        await app.StartAsync();

        host._app = app;
        host.Address = new Uri(app.Urls.First());
        return host;
    }

    /// <summary>A client that signs in as the given user, or anonymous when the user is null.</summary>
    public HttpClient Client(string? user = null, params string[] sids)
    {
        var client = new HttpClient(new HttpClientHandler { UseCookies = true }) { BaseAddress = Address };
        if (user is not null) client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, user);
        if (sids.Length > 0) client.DefaultRequestHeaders.Add(TestAuthHandler.SidsHeader, string.Join(",", sids));
        _clients.Add(client);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients) client.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        try { Directory.Delete(Folder, recursive: true); } catch (IOException) { /* temp folder */ }
    }
}
