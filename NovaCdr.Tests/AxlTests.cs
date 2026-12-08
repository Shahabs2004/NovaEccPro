using System.Net;
using System.Text;
using NovaCdr.Core.Cucm;
using NovaCdr.Core.Data;

namespace NovaCdr.Tests;

public class AxlTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _reply;
        public HttpRequestMessage? Request { get; private set; }
        public string Body { get; private set; } = "";

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) => _reply = reply;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            return _reply(request);
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };

    private const string Good =
        "<soapenv:Envelope xmlns:soapenv=\"http://schemas.xmlsoap.org/soap/envelope/\"><soapenv:Body>" +
        "<ns:executeSQLQueryResponse xmlns:ns=\"http://www.cisco.com/AXL/API/15.0\"><return>" +
        "<row><dnorpattern>301</dnorpattern><alertingname>Alert</alertingname><description/><display>Disp</display><label/>" +
        "<firstname>Test</firstname><lastname>Person</lastname><hasdevice>1</hasdevice><cfadestination/></row>" +
        "<row><dnorpattern>8400</dnorpattern><alertingname/><description>Mobile</description><display/><label/>" +
        "<firstname/><lastname/><hasdevice>0</hasdevice><cfadestination>0912000000</cfadestination></row>" +
        "</return></ns:executeSQLQueryResponse></soapenv:Body></soapenv:Envelope>";

    private static readonly AxlSettings Settings = new("cucm.example", 8443, "15.0", "axluser", "S3cret!pw");

    private static AxlDirectoryRow Row(string dn, string alerting = "", string description = "", string display = "",
        string label = "", string first = "", string last = "", bool device = false, string forward = "") =>
        new(dn, alerting, description, display, label, first, last, device, forward);

    [Fact]
    public void BuildsEnvelopeWithVersionAndEscapedSql()
    {
        var xml = AxlRequest.Build("15.0", "SELECT 1 WHERE a < 2 & b > 1");

        Assert.Contains("http://www.cisco.com/AXL/API/15.0", xml);
        Assert.Contains("a &lt; 2 &amp; b &gt; 1", xml);
        Assert.DoesNotContain("a < 2", xml);
    }

    [Fact]
    public void RejectsAVersionThatCouldBreakTheEnvelope()
    {
        Assert.Throws<AxlException>(() => AxlRequest.Build("15.0\"><x/>", "SELECT 1"));
    }

    [Fact]
    public void ParsesRowsAndEmptyElements()
    {
        var rows = AxlResponse.Parse(Good);

        Assert.Equal(2, rows.Count);
        Assert.Equal("301", rows[0].Dn);
        Assert.Equal("Test", rows[0].FirstName);
        Assert.Equal("", rows[0].Description);
        Assert.True(rows[0].HasDevice);
        Assert.False(rows[1].HasDevice);
        Assert.Equal("0912000000", rows[1].ForwardAll);
    }

    [Fact]
    public void ParsesFaultString()
    {
        const string fault = "<soapenv:Envelope xmlns:soapenv=\"http://schemas.xmlsoap.org/soap/envelope/\"><soapenv:Body>" +
                             "<soapenv:Fault><faultcode>soapenv:Server</faultcode><faultstring>Invalid column foo</faultstring></soapenv:Fault>" +
                             "</soapenv:Body></soapenv:Envelope>";

        Assert.Equal("Invalid column foo", AxlResponse.FaultOf(fault));
        Assert.Null(AxlResponse.FaultOf(Good));
        Assert.Contains("not XML", AxlResponse.FaultOf("<html><body>login"));
        Assert.Throws<AxlException>(() => AxlResponse.Parse(fault));
        Assert.Throws<AxlException>(() => AxlResponse.Parse("not xml at all"));
    }

    [Fact]
    public async Task ClientSendsSoapActionBasicAuthAndUrl()
    {
        var handler = new FakeHandler(_ => Reply(HttpStatusCode.OK, Good));

        var rows = await new AxlClient(handler).QueryDirectoryAsync(Settings, CancellationToken.None);

        Assert.Equal(2, rows.Count);
        var request = handler.Request!;
        Assert.Equal("https://cucm.example:8443/axl/", request.RequestUri!.ToString());
        Assert.Contains("CUCM:DB ver=15.0 executeSQLQuery", string.Join("", request.Headers.GetValues("SOAPAction")));
        Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
        Assert.Equal("axluser:S3cret!pw", Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization.Parameter!)));
        Assert.Contains("executeSQLQuery", handler.Body);
    }

    [Fact]
    public async Task HttpErrorBecomesReadableAxlException()
    {
        var handler = new FakeHandler(_ => Reply(HttpStatusCode.Unauthorized, "<html/>"));

        var e = await Assert.ThrowsAsync<AxlException>(() => new AxlClient(handler).QueryDirectoryAsync(Settings, CancellationToken.None));

        Assert.Contains("user name or password", e.Message);
        Assert.DoesNotContain("S3cret", e.Message);
    }

    [Fact]
    public async Task ServerFaultOnHttp500IsShown()
    {
        var handler = new FakeHandler(_ => Reply(HttpStatusCode.InternalServerError,
            "<Envelope><Body><Fault><faultstring>Column not found</faultstring></Fault></Body></Envelope>"));

        var e = await Assert.ThrowsAsync<AxlException>(() => new AxlClient(handler).QueryDirectoryAsync(Settings, CancellationToken.None));

        Assert.Equal("Column not found", e.Message);
    }

    [Fact]
    public async Task ConnectionFailureBecomesAxlException()
    {
        var handler = new FakeHandler(_ => throw new HttpRequestException("No route to host"));

        var e = await Assert.ThrowsAsync<AxlException>(() => new AxlClient(handler).QueryDirectoryAsync(Settings, CancellationToken.None));

        Assert.Contains("cucm.example:8443", e.Message);
        Assert.Contains("No route to host", e.Message);
        Assert.DoesNotContain("S3cret", e.Message);
    }

    [Fact]
    public async Task MissingHostOrUserIsExplained()
    {
        var client = new AxlClient(new FakeHandler(_ => Reply(HttpStatusCode.OK, Good)));

        await Assert.ThrowsAsync<AxlException>(() => client.QueryDirectoryAsync(Settings with { Host = " " }, CancellationToken.None));
        await Assert.ThrowsAsync<AxlException>(() => client.QueryDirectoryAsync(Settings with { User = "" }, CancellationToken.None));
        await Assert.ThrowsAsync<AxlException>(() => client.QueryDirectoryAsync(Settings with { Port = 0 }, CancellationToken.None));
    }

    [Fact]
    public async Task TestReportsHowManyNumbers()
    {
        var handler = new FakeHandler(_ => Reply(HttpStatusCode.OK, Good));

        var message = await new AxlClient(handler).TestAsync(Settings, CancellationToken.None);

        Assert.Contains("2 directory numbers", message);
    }

    [Fact]
    public void ThumbprintIgnoresSpacesColonsAndCase()
    {
        Assert.Equal("AB12CD", AxlClient.NormalizeThumbprint("ab:12 cd"));
        Assert.Equal("", AxlClient.NormalizeThumbprint(null));
    }

    [Fact]
    public void MapperMergesRowsOfOneDn()
    {
        var rows = new[]
        {
            Row("301", device: true),
            Row("301", first: "Test", last: "Person"),
            Row("301", label: "Desk")
        };

        var e = Assert.Single(DirectoryMapper.ToExtensions(rows));

        Assert.Equal(("301", "Test Person", "person", "Desk", ExtensionSource.Axl), (e.Dn, e.Name, e.Kind, e.Label, e.Source));
    }

    [Fact]
    public void MapperNamePrecedence()
    {
        string NameOf(AxlDirectoryRow r) => DirectoryMapper.ToExtensions(new[] { r }).Single().Name;

        Assert.Equal("Ali Karimi", NameOf(Row("1", "A", "D", "Disp", first: "Ali", last: "Karimi")));
        Assert.Equal("Disp", NameOf(Row("1", "A", "D", "Disp")));
        Assert.Equal("A", NameOf(Row("1", "A", "D")));
        Assert.Equal("D", NameOf(Row("1", description: "D")));
        Assert.Equal("", NameOf(Row("1")));
        Assert.Equal("Karimi", NameOf(Row("1", last: "Karimi")));
    }

    [Fact]
    public void MapperTurnsDeviceLessForwardedDnIntoShortcut()
    {
        var e = DirectoryMapper.ToExtensions(new[] { Row("8400", description: "Mobile of Ali", forward: "0912000000") }).Single();

        Assert.Equal(("shortcut", "0912000000", "Mobile of Ali"), (e.Kind, e.Destination, e.Name));

        var byLabel = DirectoryMapper.ToExtensions(new[] { Row("8401", label: "Ali mobile", forward: "0912000001") }).Single();
        Assert.Equal("Ali mobile", byLabel.Name);
    }

    [Fact]
    public void MapperGivesOtherToDeviceLessUnforwardedDn()
    {
        Assert.Equal("other", DirectoryMapper.ToExtensions(new[] { Row("700", description: "Auto attendant") }).Single().Kind);
    }

    [Fact]
    public void MapperIgnoresBlankDnAndTooLongDnAndSetsAxlSource()
    {
        var rows = new[] { Row(""), Row("  "), Row(new string('9', 65)), Row("301", device: true) };

        var result = DirectoryMapper.ToExtensions(rows);

        Assert.Equal("301", Assert.Single(result).Dn);
        Assert.Equal(ExtensionSource.Axl, result[0].Source);
    }

    [Fact]
    public void MapperShortensOverlongTextSoTheWholeSyncIsNotRefused()
    {
        var e = DirectoryMapper.ToExtensions(new[] { Row("301", description: new string('x', 500), device: true) }).Single();

        Assert.Null(ExtensionRules.Problem(e));
    }
}
