using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class CdrDownloadTests
{
    private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string CsvType = "text/csv";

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

    private static async Task<(FakeCdrServer cdr, TestHost host)> StartAsync(Func<HttpContext, Task> handler)
    {
        var cdr = await FakeCdrServer.StartAsync(handler);
        var host = await TestHost.StartAsync(s => Configured(s, cdr.Address), KnownGroups);
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        return (cdr, host);
    }

    [Fact]
    public async Task ExcelExportKeepsTypeAndDisposition()
    {
        var payload = Encoding.UTF8.GetBytes("xlsx-bytes");
        var (cdr, host) = await StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = XlsxType;
            ctx.Response.Headers["Content-Disposition"] = "attachment; filename=calls.xlsx";
            ctx.Response.ContentLength = payload.Length;
            await ctx.Response.Body.WriteAsync(payload, ctx.RequestAborted);
        });
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/api/calls/export.xlsx?from=20260101");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(XlsxType, r.Content.Headers.ContentType?.MediaType);
            Assert.Equal("attachment; filename=calls.xlsx", r.Content.Headers.ContentDisposition?.ToString());
            Assert.Equal(payload, await r.Content.ReadAsByteArrayAsync());
            Assert.Equal("/api/calls/export.xlsx", cdr.Requests[0].Path);
            Assert.Equal("?from=20260101", cdr.Requests[0].Query);
        }
    }

    [Fact]
    public async Task CsvExportKeepsTypeAndDisposition()
    {
        var payload = Encoding.UTF8.GetBytes("dn,name\r\n101,Alice\r\n");
        var (cdr, host) = await StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = CsvType;
            ctx.Response.Headers["Content-Disposition"] = "attachment; filename=extensions.csv";
            ctx.Response.ContentLength = payload.Length;
            await ctx.Response.Body.WriteAsync(payload, ctx.RequestAborted);
        });
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/api/extensions.csv");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(CsvType, r.Content.Headers.ContentType?.MediaType);
            Assert.Equal("attachment; filename=extensions.csv", r.Content.Headers.ContentDisposition?.ToString());
            Assert.Equal(payload, await r.Content.ReadAsByteArrayAsync());
        }
    }

    [Fact]
    public async Task LargeExportIsStreamedCompleteAndNotBuffered()
    {
        const int chunk = 64 * 1024;
        const int chunks = 8;
        var (cdr, host) = await StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = XlsxType;
            ctx.Response.Headers["Content-Disposition"] = "attachment; filename=calls.xlsx";
            var block = new byte[chunk];
            for (var i = 0; i < chunks; i++)
            {
                await ctx.Response.Body.WriteAsync(block, ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        });
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/api/calls/export.xlsx", HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(XlsxType, r.Content.Headers.ContentType?.MediaType);
            Assert.Null(r.Content.Headers.ContentLength);
            Assert.True(r.Headers.TransferEncodingChunked, "the portal must stream the download, not buffer it");
            using var stream = await r.Content.ReadAsStreamAsync();
            using var sink = new MemoryStream();
            await stream.CopyToAsync(sink);
            Assert.Equal(chunk * chunks, sink.Length);
        }
    }
}
