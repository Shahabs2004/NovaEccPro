using System.Net;

namespace Nova.Portal.Tests;

public class EccPathSafetyTests
{
    private static async Task<(FakeEccServer ecc, TestHost host)> SetupAsync()
    {
        var ecc = await FakeEccServer.StartAsync();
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
        return (ecc, host);
    }

    [Fact]
    public async Task BypassFormsNeverReachEcc()
    {
        var (ecc, host) = await SetupAsync();
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            // paths to try
            var paths = new List<string>
            {
                "/ecc-ui/api/portal/key%2f",
                "/ecc-ui/%2e%2e/api/portal/key",
                "/ecc-ui//api//portal//key",
                "/ecc-ui/api/portal/key%00",
                "/ecc-ui/api/portal/key%252f",
                "/ecc-ui/../api/portal/key",
            };
            foreach (var f in paths)
            {
                var before = ecc.Requests.Count;
                HttpResponseMessage r;
                try { r = await client.GetAsync(f); }
                catch (Exception e) { Console.WriteLine("EXC " + f + " -> " + e.Message); continue; }
                Assert.True(ecc.Requests.Count == before, "FORWARDED: " + f + " status=" + r.StatusCode);
            }
        }
    }

    [Fact]
    public async Task DenyListBlocksKeyEndpoint()
    {
        var (ecc, host) = await SetupAsync();
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/ecc-ui/api/portal/key");
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Empty(ecc.Requests);
        }
    }
}