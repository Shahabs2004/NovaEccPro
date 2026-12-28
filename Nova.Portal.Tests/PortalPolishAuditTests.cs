using System.Net;
using System.Text;
using System.Text.Json;

namespace Nova.Portal.Tests;

public class PortalPolishAuditTests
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

    private static HttpRequestMessage Put(object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/portal/access") { Content = JsonBody(body) };
        request.Headers.Add(PortalApi.HeaderName, "1");
        return request;
    }

    [Fact]
    public async Task BootstrapLockoutReturns409ConfirmableThenConfirmedSaveWritesAudit()
    {
        await using var host = await TestHost.StartAsync(null, KnownGroups);
        var admin = host.Client(TestData.UserName, TestData.LocalAdminsSid);

        var body = new
        {
            emergencyGroupName = TestData.EmergencyGroupName,
            allowedDomainGroups = new[] { new { name = TestData.GroupName } }
        };

        var refused = await admin.SendAsync(Put(body));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        using (var doc = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.GetProperty("confirmable").GetBoolean());
            Assert.Equal(AccessChangeGuard.ConfirmLockoutMessage,
                doc.RootElement.GetProperty("error").GetString());
        }

        var confirmed = await admin.SendAsync(Put(new
        {
            emergencyGroupName = TestData.EmergencyGroupName,
            allowedDomainGroups = new[] { new { name = TestData.GroupName } },
            confirmLockout = true
        }));
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

        var path = host.Audit.FileFor(host.Clock.GetUtcNow());
        var lines = File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>();
        Assert.Contains(lines, l => l.Contains("\"access-changed\""));
    }

    [Fact]
    public async Task DomainSaverLockoutHasNoConfirmableFlagEvenWithConfirmFlag()
    {
        await using var host = await HostAsync();
        var member = host.Client(TestData.UserName, TestData.GroupSid);

        var refused = await member.SendAsync(Put(new
        {
            emergencyGroupName = TestData.EmergencyGroupName,
            allowedDomainGroups = new[] { new { name = @"DOMAIN\NovaBackup" } },
            confirmLockout = true
        }));

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        using var doc = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.TryGetProperty("confirmable", out _));
        Assert.Equal(AccessChangeGuard.LockOutMessage,
            doc.RootElement.GetProperty("error").GetString());
    }
}
