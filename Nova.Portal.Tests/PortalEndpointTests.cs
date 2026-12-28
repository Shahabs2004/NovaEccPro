using System.Net;
using System.Text;
using System.Text.Json;

namespace Nova.Portal.Tests;

public class PortalEndpointTests
{
    private static void Configured(PortalSettings settings)
    {
        settings.EmergencyGroupName = TestData.EmergencyGroupName;
        settings.EmergencyGroupSid = TestData.EmergencySid;
        settings.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
    }

    private static void KnownGroups(FakeGroupResolver resolver)
    {
        resolver.Map[TestData.GroupName] = TestData.GroupSid;
        resolver.Map[TestData.EmergencyGroupName] = TestData.EmergencySid;
        resolver.Map[@"DOMAIN\NovaBackup"] = TestData.OtherGroupSid;
    }

    private static Task<TestHost> HostAsync() => TestHost.StartAsync(Configured, KnownGroups);

    private static StringContent JsonBody(object value) =>
        new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static object AccessBody(params string[] names) => new
    {
        emergencyGroupName = TestData.EmergencyGroupName,
        allowedDomainGroups = names.Select(name => new { name }).ToArray()
    };

    private static HttpRequestMessage Put(string path, object body, bool withHeader = true, string contentType = "application/json")
    {
        HttpContent content = contentType == "application/json"
            ? JsonBody(body)
            : new StringContent("{}", Encoding.UTF8, contentType);

        var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = content };
        if (withHeader) request.Headers.Add(PortalApi.HeaderName, "1");
        return request;
    }

    private static HttpRequestMessage Logout()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/portal/logout");
        request.Headers.Add(PortalApi.HeaderName, "1");
        return request;
    }

    private static string[] AuditLines(TestHost host)
    {
        var path = host.Audit.FileFor(host.Clock.GetUtcNow());
        return File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>();
    }

    private static int Count(TestHost host, string text) =>
        AuditLines(host).Count(line => line.Contains(text, StringComparison.Ordinal));

    [Fact]
    public async Task StateReturns401WithoutSignIn()
    {
        await using var host = await HostAsync();

        var response = await host.Client().GetAsync("/api/portal/state");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task StaticLoginAndDeniedPagesArePublic()
    {
        await using var host = await HostAsync();
        var client = host.Client();

        var login = await client.GetAsync("/login.html");
        var denied = await client.GetAsync("/denied.html");

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal("text/html", login.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Sign in is automatic", await login.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
        Assert.Contains(PortalApi.DeniedMessage, await denied.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ProtectedPageReturns403ForNonMember()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.OtherGroupSid).GetAsync("/");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains(PortalApi.DeniedMessage, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PageWithoutSignInShowsDenied()
    {
        await using var host = await HostAsync();

        var response = await host.Client().GetAsync("/");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Negotiate", response.Headers.GetValues("WWW-Authenticate").Single());
        Assert.Contains(PortalApi.DeniedMessage, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ProtectedPageReturns200ForDomainMember()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.GroupSid).GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Global Settings", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task StateReturns200AndKindForDomainMember()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.GroupSid).GetAsync("/api/portal/state");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TestData.UserName, body.RootElement.GetProperty("user").GetString());
        Assert.Equal("domain", body.RootElement.GetProperty("kind").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("version").GetString()));
    }

    [Fact]
    public async Task StateReturnsEmergencyKindFromLoopback()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.EmergencySid).GetAsync("/api/portal/state");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("emergency", body.RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task StateReturnsBootstrapKind()
    {
        await using var host = await TestHost.StartAsync(null, KnownGroups);

        var response = await host.Client(TestData.UserName, TestData.LocalAdminsSid).GetAsync("/api/portal/state");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("bootstrap", body.RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task AccessGetReturnsCurrentGroups()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.GroupSid).GetAsync("/api/portal/access");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TestData.EmergencyGroupName, body.RootElement.GetProperty("emergencyGroupName").GetString());
        Assert.Equal(TestData.EmergencySid, body.RootElement.GetProperty("emergencyGroupSid").GetString());
        var group = body.RootElement.GetProperty("allowedDomainGroups")[0];
        Assert.Equal(TestData.GroupName, group.GetProperty("name").GetString());
        Assert.Equal(TestData.GroupSid, group.GetProperty("sid").GetString());
    }

    [Fact]
    public async Task AccessPutRequiresCustomHeader()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.GroupSid)
            .SendAsync(Put("/api/portal/access", AccessBody(TestData.GroupName), withHeader: false));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AccessPutRequiresJsonContentType()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.GroupSid)
            .SendAsync(Put("/api/portal/access", AccessBody(TestData.GroupName), contentType: "text/plain"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task AccessPutSavesAndTakesEffectImmediately()
    {
        await using var host = await TestHost.StartAsync(null, KnownGroups);
        var admin = host.Client(TestData.UserName, TestData.LocalAdminsSid);
        var member = host.Client(TestData.UserName, TestData.GroupSid);

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/portal/access")).StatusCode);

        var saved = await admin.SendAsync(Put("/api/portal/access", new { emergencyGroupName = TestData.EmergencyGroupName, allowedDomainGroups = new[] { new { name = TestData.GroupName } }, confirmLockout = true }));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/portal/access")).StatusCode);

        var emergency = host.Client(TestData.UserName, TestData.EmergencySid);
        var cleared = await emergency.SendAsync(Put("/api/portal/access", new { emergencyGroupName = TestData.EmergencyGroupName, allowedDomainGroups = Array.Empty<object>(), confirmLockout = true }));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/portal/access")).StatusCode);
    }

    [Fact]
    public async Task AccessPutUnknownGroupReturns400WithMessage()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.GroupSid)
            .SendAsync(Put("/api/portal/access", AccessBody(@"DOMAIN\NovaUnknown")));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("NovaUnknown", body.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task AccessPutLockOutReturns409()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.GroupSid)
            .SendAsync(Put("/api/portal/access", AccessBody(@"DOMAIN\NovaBackup")));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("remove your own access", body.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task AccessPutByEmergencySaverIsAllowed()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.EmergencySid)
            .SendAsync(Put("/api/portal/access", new { emergencyGroupName = TestData.EmergencyGroupName, allowedDomainGroups = Array.Empty<object>(), confirmLockout = true }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(host.Settings.Current.AllowedDomainGroups);
    }

    [Fact]
    public async Task AccessPutByNonMemberReturns403()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.OtherGroupSid)
            .SendAsync(Put("/api/portal/access", AccessBody(TestData.GroupName)));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task LogoutClearsCookieAndInvalidatesSession()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/portal/state")).StatusCode);
        Assert.Equal(1, host.Sessions.Count);

        var response = await client.SendAsync(Logout());

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, host.Sessions.Count);
    }

    [Fact]
    public async Task LogoutAuditsSignout()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);

        await client.GetAsync("/api/portal/state");
        await client.SendAsync(Logout());

        Assert.Equal(1, Count(host, "\"signout\""));
    }

    [Fact]
    public async Task SecurityHeadersOnApiAndPages()
    {
        await using var host = await HostAsync();

        var response = await host.Client().GetAsync("/api/portal/state");

        Assert.StartsWith("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task SpoofedForwardedForDoesNotGrantEmergency()
    {
        await using var host = await HostAsync();
        host.Remote = IPAddress.Parse(TestData.OtherAddress);
        host.Local = IPAddress.Parse(TestData.OwnAddress);

        var client = host.Client(TestData.UserName, TestData.EmergencySid);
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");

        var response = await client.GetAsync("/api/portal/state");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task DeniedMessageIsExactText()
    {
        await using var host = await HostAsync();

        var response = await host.Client(TestData.UserName, TestData.OtherGroupSid).GetAsync("/api/portal/access");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(PortalApi.DeniedMessage, body.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task SigninAuditIsWrittenOnceAcrossRequests()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);

        await client.GetAsync("/api/portal/state");
        await client.GetAsync("/api/portal/state");
        await client.GetAsync("/api/portal/access");

        Assert.Equal(1, Count(host, "\"signin\""));
    }

    [Fact]
    public async Task RefusedRequestsAreThrottled()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.OtherGroupSid);

        for (var i = 0; i < 3; i++) await client.GetAsync("/api/portal/access");

        Assert.Equal(1, Count(host, "\"refused\""));
    }
}
