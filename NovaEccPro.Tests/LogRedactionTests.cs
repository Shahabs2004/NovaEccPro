using Xunit;
using NovaEccPro;
using NovaEccPro.Data;
using NovaEccPro.Web;
using Moq;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies that secrets never reach a log line, a failure reason or a status message:
/// configured passwords, URL user info, Authorization headers and Basic tokens are removed.
/// </summary>
public class LogRedactionTests
{
    private const string AxlSecret = "S3cretPass!";
    private const string UdsSecret = "UdsSecret9";
    private const string BasicToken = "dXNlcjpwYXNz";

    private static CucmSettings Settings() => new()
    {
        AxlEnabled = true,
        AxlHost = "cucm.example",
        AxlPort = 8443,
        AxlVersion = "15.0",
        AxlUser = "axluser",
        AxlPassword = AxlSecret,
        AxlTimeoutSeconds = 10,
        AxlQuery = "SELECT n.dnorpattern FROM numplan n",
        UdsEnabled = true,
        UdsHost = "cucm.example",
        UdsUser = "udsuser",
        UdsPassword = UdsSecret
    };

    [Fact]
    public void Redact_RemovesConfiguredPasswordsAndUrlUserInfo()
    {
        var text = $"connect https://bob:{AxlSecret}@cucm.example:8443/axl/ with {AxlSecret} and {UdsSecret}";

        var redacted = LogRedaction.Redact(text, Settings());

        Assert.DoesNotContain(AxlSecret, redacted);
        Assert.DoesNotContain(UdsSecret, redacted);
        Assert.DoesNotContain("bob:", redacted);
        Assert.Contains("https://***@cucm.example:8443/axl/", redacted);
        Assert.Contains("***", redacted);
    }

    [Fact]
    public void Redact_RemovesAuthorizationHeadersAndBasicTokens()
    {
        var text = $"Authorization: Basic {BasicToken} and standalone Basic {BasicToken}";

        var redacted = LogRedaction.Redact(text, Settings());

        Assert.DoesNotContain(BasicToken, redacted);
        Assert.Contains("Authorization: ***", redacted);
        Assert.Contains("Basic ***", redacted);
    }

    [Fact]
    public void Redact_KeepsNormalTextUnchanged()
    {
        const string text = "AXL query to https://cucm.example:8443/axl/ returned HTTP 500 Internal Server Error";

        Assert.Equal(text, LogRedaction.Redact(text, Settings()));
        Assert.Equal(string.Empty, LogRedaction.Redact(null, Settings()));
        Assert.Equal(string.Empty, LogRedaction.Redact("", Settings()));
    }

    [Fact]
    public async Task AxlClientFailureLogAndResult_AreRedacted()
    {
        var settings = Settings();
        settings.AxlHost = $"bob:{AxlSecret}@cucm.example";
        const string fault = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<soapenv:Envelope xmlns:soapenv=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soapenv:Body>
    <soapenv:Fault>
      <faultcode>soapenv:Server</faultcode>
      <faultstring>Authentication failed for password " + AxlSecret + @" with Authorization: Basic " + BasicToken + @"</faultstring>
    </soapenv:Fault>
  </soapenv:Body>
</soapenv:Envelope>";

        var logger = new RecordingLogger<CucmAxlClient>();
        var client = new CucmAxlClient(logger, _ => new StaticHandler(HttpStatusCode.Unauthorized, fault));

        var outcome = await client.QueryDetailedAsync(settings, CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Equal(401, outcome.HttpStatus);
        Assert.NotNull(outcome.ErrorText);
        Assert.DoesNotContain(AxlSecret, outcome.ErrorText);
        Assert.DoesNotContain(BasicToken, outcome.ErrorText);
        Assert.Contains("***", outcome.ErrorText);

        var messages = logger.AllMessages();
        Assert.NotEmpty(messages);
        Assert.All(messages, m =>
        {
            Assert.DoesNotContain(AxlSecret, m);
            Assert.DoesNotContain(BasicToken, m);
            Assert.DoesNotContain("bob:", m);
        });
    }

    [Fact]
    public async Task ResolverRefreshReason_IsRedacted()
    {
        var settings = Settings();
        var axl = new Mock<CucmAxlClient>(Mock.Of<ILogger<CucmAxlClient>>());
        axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AxlQueryResult(null, null, "HttpRequestException",
                $"connection to https://bob:{AxlSecret}@cucm.example:8443/axl/ failed with password {AxlSecret}"));

        var database = new Mock<Database>(TestSettingsStoreFactory.Create(), Mock.Of<ILogger<Database>>());
        var resolver = new CucmCalledNameResolver(
            database.Object,
            axl.Object,
            new Mock<CucmUdsClient>(Mock.Of<ILogger<CucmUdsClient>>()).Object,
            new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>()),
            Mock.Of<ILogger<CucmCalledNameResolver>>());

        var result = await resolver.RefreshDirectoryAsync(settings, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.DoesNotContain(AxlSecret, result.Message);
        Assert.DoesNotContain("bob:", result.Message);
        Assert.Contains("https://***@cucm.example:8443/axl/", result.Message);
        Assert.Contains("HttpRequestException:", result.Message);
    }

    [Fact]
    public void AuthFailure_IsDetectedFromStatusOrFaultText()
    {
        Assert.True(new CucmRefreshResult(false, 0, "x", 401, null, "Unauthorized").IsAuthFailure);
        Assert.True(new CucmRefreshResult(false, 0, "x", 403, null, "Forbidden").IsAuthFailure);
        Assert.True(new CucmRefreshResult(false, 0, "x", 500, null,
            "Internal Server Error: AXL Error: Authentication failed").IsAuthFailure);
        Assert.False(new CucmRefreshResult(false, 0, "x", 500, null, "Internal Server Error").IsAuthFailure);
        Assert.False(new CucmRefreshResult(false, 0, "x", null, "Empty", "0 rows").IsAuthFailure);
    }

    private sealed class StaticHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _content;

        public StaticHandler(HttpStatusCode status, string content)
        {
            _status = status;
            _content = content;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_content, Encoding.UTF8, "text/xml"),
                RequestMessage = request
            });
    }
}
