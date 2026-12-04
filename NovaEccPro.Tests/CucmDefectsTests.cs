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
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NovaEccPro.Tests;

/// <summary>
/// Remaining defects: the DID mapping reported the wrong source, UDS compared raw numbers and
/// hid connection errors from the Test button, the UDS thumbprint check rejected a pinned
/// self-signed certificate, and the cleanup regex could not be cleared.
/// </summary>
public class CucmDefectsTests
{
    private static CucmSettings AxlFirstSettings() => new()
    {
        AxlEnabled = true,
        AxlHost = "cucm.example",
        AxlQuery = CucmSettings.AxlDefaultQuery,
        UdsEnabled = false,
        SourcePriority = "Axl,PhoneBook",
        NameFieldPriority = "FirstLast",
        NameFormat = "{FirstName} {LastName}",
        DidMappings = "7132921400=400",
        CacheSeconds = 300,
        NegativeCacheSeconds = 60
    };

    private static CucmAxlClient.AxlRow Row(string dn, string first, string last) =>
        new(new List<string> { dn, "IT", "IT", "", "", "", "", first, last });

    [Fact]
    public async Task DidMapping_ReportsTheSourceThatAnswered()
    {
        var settings = AxlFirstSettings();
        var cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
        cache.LoadFromAxl(new[] { Row("400", "Shahab", "Sadeghi") }, settings);

        var database = new Mock<Database>(TestSettingsStoreFactory.Create(), Mock.Of<ILogger<Database>>());
        database.Setup(d => d.LookupAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(((string?)null, (string?)null));

        var resolver = new CucmCalledNameResolver(
            database.Object,
            new Mock<CucmAxlClient>(Mock.Of<ILogger<CucmAxlClient>>()).Object,
            new Mock<CucmUdsClient>(Mock.Of<ILogger<CucmUdsClient>>()).Object,
            cache,
            Mock.Of<ILogger<CucmCalledNameResolver>>());

        var result = await resolver.ResolveAsync(settings, null, "7132921400", CancellationToken.None);

        Assert.Equal("Shahab Sadeghi", result.name);
        Assert.Equal("Axl", result.source);
        Assert.Equal("DID mapping", result.matchedField);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;
        private readonly Exception? _throw;

        public FakeHandler(HttpStatusCode status, string body, Exception? toThrow = null)
        {
            _status = status;
            _body = body;
            _throw = toThrow;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_throw is not null) throw _throw;

            return Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json"),
                RequestMessage = request
            });
        }
    }

    private static CucmUdsClient Uds(HttpStatusCode status, string body, Exception? toThrow = null) =>
        new(Mock.Of<ILogger<CucmUdsClient>>(), _ => new FakeHandler(status, body, toThrow));

    private static CucmSettings UdsSettings() => new()
    {
        UdsEnabled = true,
        UdsHost = "cucm.example",
        UdsPort = 8443,
        UdsTimeoutSeconds = 5
    };

    [Fact]
    public async Task Uds_ResolveAsync_MatchesAUserNumberWrittenInAnotherFormat()
    {
        const string json =
            "{\"users\":[{\"phoneNumber\":\"+98 912 123 4567\",\"firstName\":\"Shahab\",\"lastName\":\"Sadeghi\"}]}";
        var client = Uds(HttpStatusCode.OK, json);

        var name = await client.ResolveAsync(UdsSettings(), "09121234567", CancellationToken.None);

        Assert.Equal("Shahab Sadeghi", name);
    }

    [Fact]
    public async Task Uds_ResolveAsync_RejectsAmbiguousMatches()
    {
        const string json =
            "{\"users\":[" +
            "{\"phoneNumber\":\"09121234567\",\"displayName\":\"One\"}," +
            "{\"phoneNumber\":\"9121234567\",\"displayName\":\"Two\"}]}";
        var client = Uds(HttpStatusCode.OK, json);

        var name = await client.ResolveAsync(UdsSettings(), "09121234567", CancellationToken.None);

        Assert.Null(name);
    }

    [Fact]
    public async Task Uds_TestAsync_ReportsTheHttpStatus()
    {
        var client = Uds(HttpStatusCode.InternalServerError, "<error>boom</error>");

        var result = await client.TestAsync(UdsSettings(), "400", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("500", result.Message);
    }

    [Fact]
    public async Task Uds_TestAsync_ReportsTheConnectionError()
    {
        var client = Uds(HttpStatusCode.OK, "", new HttpRequestException("No route to host"));

        var result = await client.TestAsync(UdsSettings(), "400", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("No route to host", result.Message);
    }

    [Fact]
    public async Task Uds_TestAsync_SuccessWithoutAMatchStillReportsTheStatus()
    {
        var client = Uds(HttpStatusCode.OK, "{\"users\":[]}");

        var result = await client.TestAsync(UdsSettings(), "400", CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Contains("200", result.Message);
        Assert.Contains("no single user matches", result.Message);
    }

    private static X509Certificate2 SelfSignedCertificate(string commonName)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN={commonName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    [Fact]
    public void Tls_MatchingThumbprint_AcceptsASelfSignedCertificate()
    {
        using var certificate = SelfSignedCertificate("cucm.test");
        var accept = TlsValidation.CreateThumbprintCheck(certificate.Thumbprint);

        Assert.True(accept(null!, certificate, null, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    public void Tls_NonMatchingThumbprint_RejectsTheCertificate()
    {
        using var certificate = SelfSignedCertificate("cucm.test");
        var accept = TlsValidation.CreateThumbprintCheck("00112233445566778899AABBCCDDEEFF00112233");

        Assert.False(accept(null!, certificate, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(accept(null!, certificate, null, SslPolicyErrors.None));
    }

    [Fact]
    public void Tls_NoThumbprint_KeepsTheDefaultChainValidation()
    {
        using var certificate = SelfSignedCertificate("cucm.test");
        var accept = TlsValidation.CreateThumbprintCheck(string.Empty);

        Assert.False(accept(null!, certificate, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(accept(null!, certificate, null, SslPolicyErrors.None));
    }

    [Fact]
    public void Settings_EmptyCleanupRegex_ClearsTheSavedValue()
    {
        var current = new AppSettings
        {
            Cucm = new CucmSettings { NameCleanupRegex = @"\s+@.*$", NameCleanupReplacement = "x" }
        };

        var dto = SettingsDto.From(current);
        dto.Cucm.NameCleanupRegex = string.Empty;
        dto.Cucm.NameCleanupReplacement = string.Empty;

        var updated = dto.ApplyTo(current);

        Assert.Equal(string.Empty, updated.Cucm.NameCleanupRegex);
        Assert.Equal(string.Empty, updated.Cucm.NameCleanupReplacement);
    }

    [Fact]
    public void Settings_AbsentCleanupRegex_KeepsTheSavedValue()
    {
        var current = new AppSettings
        {
            Cucm = new CucmSettings { NameCleanupRegex = @"\s+@.*$", NameCleanupReplacement = "x" }
        };

        var dto = SettingsDto.From(current);
        dto.Cucm.NameCleanupRegex = null;
        dto.Cucm.NameCleanupReplacement = null;

        var updated = dto.ApplyTo(current);

        Assert.Equal(@"\s+@.*$", updated.Cucm.NameCleanupRegex);
        Assert.Equal("x", updated.Cucm.NameCleanupReplacement);
    }
}
