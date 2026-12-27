using System.Net;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class EccLargeBodyTests
{
    [Fact]
    public async Task LargeBodyHeadersCorrectAndComplete()
    {
        var payload = new string('a', 100_000);
        var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.Headers["Content-Security-Policy"] = "default-src *";
            return ctx.Response.WriteAsync(payload);
        });
        var host = await TestHost.StartAsync(s =>
        {
            s.EmergencyGroupName = TestData.EmergencyGroupName;
            s.EmergencyGroupSid = TestData.EmergencySid;
            s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
            s.EccBaseUrl = ecc.Address.ToString().TrimEnd('/');
        }, r =>
        {
            r.Map[TestData.GroupName] = TestData.GroupSid;
            r.Map[TestData.EmergencyGroupName] = TestData.EmergencySid;
        });
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/ecc-ui/api/ping");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("SAMEORIGIN", r.Headers.GetValues("X-Frame-Options").Single());
            var csp = r.Headers.GetValues("Content-Security-Policy").Single();
            Assert.Contains("unsafe-inline", csp);
            var body = await r.Content.ReadAsStringAsync();
            Assert.Equal(payload.Length, body.Length);
        }
    }
}