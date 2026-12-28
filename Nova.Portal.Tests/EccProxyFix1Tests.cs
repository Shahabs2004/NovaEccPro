using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class EccProxyFix1Tests
{
    private static void Configured(PortalSettings s, Uri eccBase)
    {
        s.EmergencyGroupName = TestData.EmergencyGroupName;
        s.EmergencyGroupSid = TestData.EmergencySid;
        s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
        s.EccBaseUrl = eccBase.ToString().TrimEnd('/');
    }
    private static void KnownGroups(FakeGroupResolver r)
    {
        r.Map[TestData.GroupName] = TestData.GroupSid;
        r.Map[TestData.EmergencyGroupName] = TestData.EmergencySid;
    }

    // F1 (1): redirect to login is NOT followed; problem page returned; one request only.
    [Fact]
    public async Task LoginRedirectNotFollowedProblemPageOneRequest()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            if (ctx.Request.Path.Value == "/login.html")
            {
                ctx.Response.StatusCode = 200;
                return ctx.Response.WriteAsync("UNIQUE_LOGIN_MARKER_XYZ");
            }
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = "login.html";
            return Task.CompletedTask;
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Contains(EccProxy.RejectedKeyMessage, body);
        Assert.DoesNotContain("UNIQUE_LOGIN_MARKER_XYZ", body);
        Assert.Single(ecc.Requests);
    }

    // F1 (2): 302 Location /foo becomes /ecc-ui/foo, one request.
    [Fact]
    public async Task RedirectFooOneRequest()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = "/foo";
            return Task.CompletedTask;
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var handler = new HttpClientHandler { UseCookies = true, AllowAutoRedirect = false };
        var client = new HttpClient(handler) { BaseAddress = host.Address };
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, TestData.UserName);
        client.DefaultRequestHeaders.Add(TestAuthHandler.SidsHeader, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/api/ping");
        Assert.Equal(HttpStatusCode.Found, r.StatusCode);
        Assert.Equal("/ecc-ui/foo", r.Headers.Location?.ToString());
        Assert.Single(ecc.Requests);
    }

    // F1 (3): status endpoint with ECC redirecting to login returns key-rejected.
    [Fact]
    public async Task StatusRedirectToLoginKeyRejected()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = "login.html";
            return Task.CompletedTask;
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/api/portal/ecc/status");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Contains("\"key-rejected\"", body);
    }

    // F1 (4): invoker created once across two proxied requests.
    [Fact]
    public async Task InvokerCreatedOnce()
    {
        var calls = 0;
        HttpMessageInvoker? shared = null;
        Func<HttpMessageInvoker> factory = () =>
        {
            calls++;
            shared ??= EccProxy.CreateInvoker();
            return shared!;
        };

        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("ok");
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups, null, factory);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        await client.GetAsync("/ecc-ui/api/ping");
        await client.GetAsync("/ecc-ui/api/ping");
        Assert.Equal(1, calls);
    }

    // F2: connection refused -> 502 problem page with did-not-answer text; API -> JSON.
    [Fact]
    public async Task ConnectionRefusedPageAndApi()
    {
        // closed port
        var closedBase = "http://127.0.0.1:1"; // unlikely open
        await using var host = await TestHost.StartAsync(s =>
        {
            s.EmergencyGroupName = TestData.EmergencyGroupName;
            s.EmergencyGroupSid = TestData.EmergencySid;
            s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
            s.EccBaseUrl = closedBase;
        }, r =>
        {
            r.Map[TestData.GroupName] = TestData.GroupSid;
            r.Map[TestData.EmergencyGroupName] = TestData.EmergencySid;
        });
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var rPage = await client.GetAsync("/ecc-ui/");
        var bodyPage = await rPage.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, rPage.StatusCode);
        Assert.Contains(EccProxy.DidNotAnswerMessage, bodyPage);

        var req = new HttpRequestMessage(HttpMethod.Get, "/ecc-ui/api/ping");
        var rApi = await client.SendAsync(req);
        var bodyApi = await rApi.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, rApi.StatusCode);
        Assert.Contains(EccProxy.DidNotAnswerMessage, bodyApi);

        // audit line present with status 502
        var auditText = File.ReadAllText(Path.Combine(host.Folder, "logs", Directory.GetFiles(Path.Combine(host.Folder, "logs")).First()));
        Assert.Contains("\"ecc-request\"", auditText);
        Assert.Contains("\"upstreamStatus\":502", auditText);
    }

    // F2: rejected-key keeps distinct text.
    [Fact]
    public async Task RejectedKeyDistinctText()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 401;
            return ctx.Response.WriteAsync("login page");
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/api/ping");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Contains(EccProxy.RejectedKeyMessage, body);
        Assert.DoesNotContain(EccProxy.DidNotAnswerMessage, body);
    }

    // F3: CSRF refusal audits with user name and ecc-request 403, no query text.
    [Fact]
    public async Task CsrfRefusalAuditedWithUser()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("ok");
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var req = new HttpRequestMessage(HttpMethod.Post, "/ecc-ui/api/contacts?secret=1")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        // cross-site origin
        req.Headers.Add("Origin", "http://evil.example");
        req.Headers.Add(PortalApi.HeaderName, "1");
        var r = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Empty(ecc.Requests);

        var logDir = Path.Combine(host.Folder, "logs");
        var file = Directory.GetFiles(logDir).First();
        var auditText = File.ReadAllText(Path.Combine(logDir, file));
        Assert.Contains("NovaUser", auditText);
        Assert.Contains("\"ecc-request\"", auditText);
        Assert.Contains("\"upstreamStatus\":403", auditText);
        Assert.DoesNotContain("secret=1", auditText);
        Assert.Contains("\"ecc-request\"", auditText);
        Assert.Contains("\"upstreamStatus\":403", auditText);
        Assert.DoesNotContain("secret=1", auditText);
    }

    // F4: case preserved in forwarding and audit; deny list still blocks.
    [Fact]
    public async Task CasePreservedForwarded()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("ok");
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/api/Some/Mixed/Case");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Single(ecc.Requests);
        Assert.Equal("/api/Some/Mixed/Case", ecc.Requests[0].Path);

        var logDir = Path.Combine(host.Folder, "logs");
        // trigger an audited request? GET not audited by default; use audit path check via normalized? 
        // Instead verify deny still blocks case variants
        var r2 = await client.GetAsync("/ecc-ui/API/Portal/KEY");
        Assert.Equal(HttpStatusCode.Forbidden, r2.StatusCode);
        var r3 = await client.GetAsync("/ecc-ui/api/SERVICE/Install");
        // GET not in deny methods for service/install (only POST/DELETE), so not denied; use POST
        var postReq = new HttpRequestMessage(HttpMethod.Post, "/ecc-ui/api/service/install")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        postReq.Headers.Add(PortalApi.HeaderName, "1");
        // same-origin: set origin to host address
        postReq.Headers.Add("Origin", host.Address.ToString().TrimEnd('/'));
        var r4 = await client.SendAsync(postReq);
        Assert.Equal(HttpStatusCode.Forbidden, r4.StatusCode);
    }

    // F4: audit path keeps original case (use a state-changing request that is audited).
    [Fact]
    public async Task AuditPathKeepsCase()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("ok");
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var req = new HttpRequestMessage(HttpMethod.Post, "/ecc-ui/api/Some/Mixed/Case")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        req.Headers.Add(PortalApi.HeaderName, "1");
        req.Headers.Add("Origin", host.Address.ToString().TrimEnd('/'));
        // Sec-Fetch-Site same-origin not set; origin matches so CSRF passes
        var r = await client.SendAsync(req);
        Assert.True(r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.BadGateway || r.StatusCode == HttpStatusCode.NotFound);

        var logDir = Path.Combine(host.Folder, "logs");
        var file = Directory.GetFiles(logDir).First();
        // The client can get the complete response before the portal writes the audit line.
        var auditText = "";
        for (var i = 0; i < 100 && !auditText.Contains("/api/Some/Mixed/Case"); i++)
        {
            try { auditText = File.ReadAllText(Path.Combine(logDir, file)); }
            catch (IOException) { }
            if (!auditText.Contains("/api/Some/Mixed/Case")) await Task.Delay(20);
        }
        Assert.Contains("/api/Some/Mixed/Case", auditText);
    }

    // F5: authenticated non-member 403 under /ecc-ui uses strict headers not ECC CSP.
    [Fact]
    public async Task NonMemberEccUiStrictHeaders()
    {
        await using var ecc = await FakeEccServer.StartAsync();
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        // user not in allowed groups: use unknown sid
        var client = host.Client("unknownuser", "S-1-0-0");
        var r = await client.GetAsync("/ecc-ui/");
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        var csp = r.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
    }

    // F6: key store caching.
    [Fact]
    public void KeyStoreCachesRead()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ecc-key-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var counter = new int[] { 0 };
            var protector = new CountingProtector(counter);
            var store1 = new EccKeyStore(folder, protector);
            var key = EccKeyStore.GenerateKey();
            store1.SetKey(key);
            // fresh store shares the file but has an empty cache
            var store2 = new EccKeyStore(folder, protector);
            counter[0] = 0;
            Assert.Equal(key, store2.GetKey());
            Assert.Equal(1, counter[0]);
            Assert.Equal(key, store2.GetKey());
            Assert.Equal(1, counter[0]); // cached, no second read
            // SetKey replaces cached value
            var key3 = EccKeyStore.GenerateKey();
            store2.SetKey(key3);
            Assert.Equal(key3, store2.GetKey());
            Assert.NotEqual(key, store2.GetKey());
            // corrupt file means no key: new store on corrupt file
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void KeyStoreCorruptFileNoKey()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ecc-key-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "ecc.key"), new byte[] { 1, 2, 3 });
            var store = new EccKeyStore(folder, new FakeProtector2());
            Assert.False(store.HasKey());
            Assert.Null(store.GetKey());
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    private sealed class CountingProtector : IKeyProtector
    {
        public readonly int[] Counter;
        public CountingProtector(int[] counter) { Counter = counter; }
        public byte[] Protect(byte[] data) { var b = data.ToArray(); Array.Reverse(b); return b; }
        public byte[] Unprotect(byte[] data)
        {
            Counter[0]++;
            if (data.Length == 3) throw new System.Security.Cryptography.CryptographicException("corrupt");
            var b = data.ToArray(); Array.Reverse(b); return b;
        }
    }

    private sealed class FakeProtector2 : IKeyProtector
    {
        public byte[] Protect(byte[] data) { var b = data.ToArray(); Array.Reverse(b); return b; }
        public byte[] Unprotect(byte[] data)
        {
            if (data.Length == 3) throw new System.Security.Cryptography.CryptographicException("corrupt");
            var b = data.ToArray(); Array.Reverse(b); return b;
        }
    }
}
