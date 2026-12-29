using System.Net;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class CdrBodyLimitTests
{
    private static void Configured(PortalSettings s, Uri cdrBase)
    {
        s.EmergencyGroupName = TestData.EmergencyGroupName;
        s.EmergencyGroupSid = TestData.EmergencySid;
        s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
        s.CdrBaseUrl = cdrBase.ToString().TrimEnd('/');
    }

    private static void KnownGroups(FakeGroupResolver r)
    {
        r.Map[TestData.GroupName] = TestData.GroupSid;
        r.Map[TestData.EmergencyGroupName] = TestData.EmergencySid;
    }

    private static async Task<(FakeCdrServer cdr, TestHost host)> StartAsync()
    {
        var cdr = await FakeCdrServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("ok");
        });
        var host = await TestHost.StartAsync(s => Configured(s, cdr.Address), KnownGroups);
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        return (cdr, host);
    }

    private static HttpRequestMessage Upload(string path, int bytes)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(new byte[bytes])
        };
        request.Content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("text/csv");
        request.Headers.Add(PortalApi.HeaderName, "1");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return request;
    }

    [Fact]
    public async Task CsvImportAcceptsALargeBody()
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.SendAsync(Upload("/cdr-ui/api/extensions/import", 2 * 1024 * 1024));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var record = Assert.Single(cdr.Requests);
            Assert.Equal("/api/extensions/import", record.Path);
            Assert.Equal(2L * 1024 * 1024, record.BodyLength);
        }
    }

    [Fact]
    public async Task SmallBodyIsAllowedElsewhere()
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.SendAsync(Upload("/cdr-ui/api/axl/test", 500 * 1024));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(500L * 1024, cdr.Requests[0].BodyLength);
        }
    }

    [Fact]
    public async Task OtherPathsRejectABodyOverOneMegabyte()
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            HttpResponseMessage r;
            try
            {
                r = await client.SendAsync(Upload("/cdr-ui/api/axl/test", 2 * 1024 * 1024));
            }
            catch (Exception)
            {
                // The connection was cut by the size limit. That is the failure we want.
                Assert.All(cdr.Requests, request => Assert.True(request.BodyLength < 2L * 1024 * 1024));
                return;
            }

            Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
            Assert.All(cdr.Requests, request => Assert.True(request.BodyLength < 2L * 1024 * 1024,
                "a body over the limit reached CDR complete"));
        }
    }
}
