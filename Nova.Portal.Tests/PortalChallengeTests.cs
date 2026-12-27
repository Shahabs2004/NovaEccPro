using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Nova.Portal.Tests;

public class PortalChallengeTests
{
    private static Task<TestHost> HostAsync() => TestHost.StartAsync();

    [Fact]
    public async Task UnauthenticatedPageReturns401WithNegotiateHeader()
    {
        await using var host = await HostAsync();

        var response = await host.Client().GetAsync("/");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Negotiate", response.Headers.GetValues("WWW-Authenticate").Single());
    }

    [Fact]
    public async Task UnauthenticatedStateReturns401WithNegotiateHeaderAndSignInMessage()
    {
        await using var host = await HostAsync();

        var response = await host.Client().GetAsync("/api/portal/state");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Negotiate", response.Headers.GetValues("WWW-Authenticate").Single());
        using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(PortalApi.SignInMessage, body.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task UnauthenticatedPutWithHeaderReturns401WithNegotiateHeader()
    {
        await using var host = await HostAsync();

        var request = new HttpRequestMessage(HttpMethod.Put, "/api/portal/access")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Add(PortalApi.HeaderName, "1");

        var response = await host.Client().SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Negotiate", response.Headers.GetValues("WWW-Authenticate").Single());
    }

    [Fact]
    public async Task AuthenticatedNonMemberGets403WithoutChallengeHeader()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.OtherGroupSid);

        var page = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.False(page.Headers.Contains("WWW-Authenticate"));

        var state = await client.GetAsync("/api/portal/state");
        Assert.Equal(HttpStatusCode.Forbidden, state.StatusCode);
        Assert.False(state.Headers.Contains("WWW-Authenticate"));

        var access = await client.GetAsync("/api/portal/access");
        Assert.Equal(HttpStatusCode.Forbidden, access.StatusCode);
        Assert.False(access.Headers.Contains("WWW-Authenticate"));
    }

    [Fact]
    public async Task PublicPagesReturn200WithoutChallengeHeader()
    {
        await using var host = await HostAsync();
        var client = host.Client();

        foreach (var path in new[] { "/login.html", "/denied.html", "/portal.css", "/portal.js" })
        {
            var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains("WWW-Authenticate"));
        }
    }

    [Fact]
    public async Task RealNegotiateHandlerReturns401WithNegotiateHeader()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novaportal-real-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var store = new PortalSettingsStore(folder);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0, listen => { listen.Protocols = HttpProtocols.Http1; });
        });
        PortalAuth.AddPortalAuthentication(builder.Services);

        var clock = new ManualClock();
        var sessions = new PortalSessions(clock);
        var audit = new PortalAuditService(folder, clock);
        var resolver = new FakeGroupResolver();
        PortalApi.Configure(builder, new PortalServices(store, sessions, audit, clock, resolver, new EccKeyStore(folder)));

        var app = builder.Build();
        PortalApi.Map(app);
        await app.StartAsync();
        try
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            using var client = new HttpClient { BaseAddress = new Uri(addresses.Addresses.First()) };

            var response = await client.GetAsync("/");

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Contains("Negotiate", response.Headers.GetValues("WWW-Authenticate").Single());
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void PortalServicesAuthSchemeDefaultsToNegotiate()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novaportal-default-" + Guid.NewGuid().ToString("N"));
        var services = new PortalServices(
            new PortalSettingsStore(folder),
            new PortalSessions(TimeProvider.System),
            new PortalAuditService(folder, TimeProvider.System),
            TimeProvider.System,
            new FakeGroupResolver(),
            new EccKeyStore(folder));

        Assert.Equal(Microsoft.AspNetCore.Authentication.Negotiate.NegotiateDefaults.AuthenticationScheme, services.AuthScheme);
    }
}