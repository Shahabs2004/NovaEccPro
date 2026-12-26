using Xunit;
using NovaEccPro;
using NovaEccPro.Web;
using Moq;
using Microsoft.Extensions.Logging;
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies the AXL SOAP request the app actually sends (URL, namespace, SOAPAction, body)
/// and how the CUCM response is parsed. The row fixture is a real CUCM 15 response.
/// </summary>
public class AxlRequestTests
{
    private const string RealRow =
        "<row><dnorpattern>400</dnorpattern><alertingname>Sadeghi @ IT(400)</alertingname>" +
        "<description>Sadeghi @ IT(400)</description><display>Sadeghi @ IT(400)</display>" +
        "<label>Sadeghi @ IT(400)</label><firstname>Shahab</firstname><lastname>Sadeghi</lastname></row>";

    private static string SoapResponse(string inner) => $@"<?xml version=""1.0"" encoding=""UTF-8""?>
<soapenv:Envelope xmlns:soapenv=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soapenv:Body>
    <ns:executeSQLQueryResponse xmlns:ns=""http://www.cisco.com/AXL/API/15.0"">
      {inner}
    </ns:executeSQLQueryResponse>
  </soapenv:Body>
</soapenv:Envelope>";

    private sealed class Capture
    {
        public int Calls;
        public HttpRequestMessage? Request;
        public string? Body;
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly Capture _capture;
        private readonly HttpStatusCode _status;
        private readonly string _content;

        public CapturingHandler(Capture capture, HttpStatusCode status, string content)
        {
            _capture = capture;
            _status = status;
            _content = content;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _capture.Calls++;
            _capture.Request = request;
            _capture.Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(_content, Encoding.UTF8, "text/xml"),
                RequestMessage = request
            };
        }
    }

    private static (CucmAxlClient Client, Capture Capture) Create(HttpStatusCode status, string content)
    {
        var capture = new Capture();
        var client = new CucmAxlClient(Mock.Of<ILogger<CucmAxlClient>>(), _ => new CapturingHandler(capture, status, content));
        return (client, capture);
    }

    private static CucmSettings Settings(string version = "15.0", string query = "SELECT n.dnorpattern FROM numplan n") => new()
    {
        AxlEnabled = true,
        AxlHost = "10.0.0.1",
        AxlPort = 8443,
        AxlVersion = version,
        AxlUser = "axluser",
        AxlPassword = "axlpass",
        AxlTimeoutSeconds = 10,
        AxlQuery = query
    };

    [Fact]
    public async Task QueryAsync_PostsToAxlRoot_WithConfiguredNamespaceAndSoapAction()
    {
        var (client, capture) = Create(HttpStatusCode.OK, SoapResponse($"<return>{RealRow}</return>"));

        var rows = await client.QueryAsync(Settings(), CancellationToken.None);

        Assert.NotNull(rows);
        Assert.Equal(new Uri("https://10.0.0.1:8443/axl/"), capture.Request!.RequestUri);
        Assert.Equal(HttpMethod.Post, capture.Request.Method);
        Assert.Equal("CUCM:DB ver=15.0 executeSQLQuery", Assert.Single(capture.Request.Headers.GetValues("SOAPAction")));

        var operation = XDocument.Parse(capture.Body!).Descendants()
            .Single(e => e.Name.LocalName == "executeSQLQuery");
        Assert.Equal("http://www.cisco.com/AXL/API/15.0", operation.Name.NamespaceName);

        // The CUCM 15 row flows through the real parser in query column order.
        var row = Assert.Single(rows);
        Assert.Equal("400", row[0]);
        Assert.Equal("Sadeghi @ IT(400)", row[1]);
        Assert.Equal("Sadeghi @ IT(400)", row[3]);
        Assert.Equal("Sadeghi @ IT(400)", row[4]);
        Assert.Equal("Sadeghi @ IT(400)", row[6]);
        Assert.Equal("Shahab", row[7]);
        Assert.Equal("Sadeghi", row[8]);
    }

    [Fact]
    public async Task QueryAsync_UsesConfiguredVersionInNamespaceAndSoapAction()
    {
        var (client, capture) = Create(HttpStatusCode.OK, SoapResponse("<return/>"));

        await client.QueryAsync(Settings(version: "12.5"), CancellationToken.None);

        var operation = XDocument.Parse(capture.Body!).Descendants()
            .Single(e => e.Name.LocalName == "executeSQLQuery");
        Assert.Equal("http://www.cisco.com/AXL/API/12.5", operation.Name.NamespaceName);
        Assert.Equal("CUCM:DB ver=12.5 executeSQLQuery", Assert.Single(capture.Request!.Headers.GetValues("SOAPAction")));
    }

    [Fact]
    public async Task TestAsync_NonSuccessStatus_ReportsStatusCodeAndCucmFaultString()
    {
        const string fault = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<soapenv:Envelope xmlns:soapenv=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soapenv:Body>
    <soapenv:Fault>
      <faultcode>soapenv:Server</faultcode>
      <faultstring>AXL Error: SQL error while running the query</faultstring>
    </soapenv:Fault>
  </soapenv:Body>
</soapenv:Envelope>";
        var (client, _) = Create(HttpStatusCode.InternalServerError, fault);

        var result = await client.TestAsync(Settings(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("500", result.Message);
        Assert.Contains("AXL Error: SQL error while running the query", result.Message);
    }

    [Fact]
    public async Task TestAsync_Success_ReportsStatusAndRowCount()
    {
        var (client, _) = Create(HttpStatusCode.OK, SoapResponse($"<return>{RealRow}</return>"));

        var result = await client.TestAsync(Settings(), CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Contains("200", result.Message);
        Assert.Contains("1 row", result.Message);
    }

    [Fact]
    public async Task QueryAsync_QueryWithSemicolon_IsRejectedWithoutSending()
    {
        var (client, capture) = Create(HttpStatusCode.OK, SoapResponse("<return/>"));

        var rows = await client.QueryAsync(
            Settings(query: "SELECT n.dnorpattern FROM numplan n; DELETE FROM numplan"), CancellationToken.None);

        Assert.Null(rows);
        Assert.Equal(0, capture.Calls);
    }

    [Theory]
    [InlineData(null, 10, "")]
    [InlineData("", 10, "")]
    [InlineData("abc", 10, "abc")]
    [InlineData("abcde", 5, "abcde")]
    [InlineData("abcdef", 3, "abc…")]
    public void Truncate_HandlesNullEmptyAndLongValues(string? value, int maxLength, string expected)
    {
        Assert.Equal(expected, CucmAxlClient.Truncate(value, maxLength));
    }
}
