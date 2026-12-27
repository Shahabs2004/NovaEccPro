using System.Net;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class EccTimeoutTests
{
    private static async Task<(FakeEccServer ecc, TestHost host)> SetupAsync(TimeSpan eccTimeout, int delayMs)
    {
        var ecc = await FakeEccServer.StartAsync(async ctx =>
        {
            await Task.Delay(delayMs, ctx.RequestAborted);
            ctx.Response.StatusCode = 200;
            await ctx.Response.WriteAsync("ok");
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
        }, eccTimeout);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());
        return (ecc, host);
    }

    [Fact]
    public async Task SlowEccGives502()
    {
        var (ecc, host) = await SetupAsync(TimeSpan.FromMilliseconds(200), 2000);
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/ecc-ui/api/ping");
            Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
            var body = await r.Content.ReadAsStringAsync();
            Assert.Contains(EccProxy.DidNotAnswerMessage, body);
            var logDir = Path.Combine(host.Folder, "logs");
            var file = Directory.GetFiles(logDir).First();
            var auditText = File.ReadAllText(Path.Combine(logDir, file));
            Assert.Contains("\"ecc-request\"", auditText);
            Assert.Contains("\"upstreamStatus\":502", auditText);
        }
    }

    [Fact]
    public async Task QuickRequestUnaffected()
    {
        var (ecc, host) = await SetupAsync(TimeSpan.FromSeconds(5), 10);
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/ecc-ui/api/ping");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        }
    }
}