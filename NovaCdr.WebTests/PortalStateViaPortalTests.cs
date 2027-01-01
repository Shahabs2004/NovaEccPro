using System.Text.Json;

namespace NovaCdr.WebTests;

/// <summary>
/// Guards the viaPortal field of /api/state. The CDR page uses it to replace the three
/// portal-only cards with a note when the page is opened through the Nova Portal.
/// </summary>
public class PortalStateViaPortalTests
{
    private const string FakeKey = "this-is-a-fake-test-key-1234567890";

    private static string Hash => PortalKeyGate.HashKey(FakeKey);

    private static async Task<(string Body, JsonElement State)> GetState(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        return (body, JsonDocument.Parse(body).RootElement);
    }

    [Fact]
    public async Task ValidPortalKey_ReturnsViaPortalTrue_AndNoKeyOrHash()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = Hash);
        var client = host.NewClient();
        client.DefaultRequestHeaders.Add(PortalKeyGate.HeaderName, FakeKey);

        var (body, state) = await GetState(await client.GetAsync("/api/state"));

        Assert.True(state.GetProperty("signedIn").GetBoolean());
        Assert.True(state.GetProperty("viaPortal").GetBoolean());
        Assert.DoesNotContain(FakeKey, body);
        Assert.DoesNotContain(Hash, body);
    }

    [Fact]
    public async Task NormalSessionRequest_ReturnsViaPortalFalse()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = Hash);
        var client = await host.SignedInClientAsync();

        var (body, state) = await GetState(await client.GetAsync("/api/state"));

        Assert.True(state.GetProperty("signedIn").GetBoolean());
        Assert.False(state.GetProperty("viaPortal").GetBoolean());
        Assert.DoesNotContain(FakeKey, body);
        Assert.DoesNotContain(Hash, body);
    }

    [Fact]
    public async Task PortalKeyAndSessionCookie_ReturnsViaPortalFalse()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = Hash);
        var client = await host.SignedInClientAsync();
        client.DefaultRequestHeaders.Add(PortalKeyGate.HeaderName, FakeKey);

        var (_, state) = await GetState(await client.GetAsync("/api/state"));

        // The portal proxy strips cookies and sends only the portal key, so a request with a real
        // session cookie came from the CDR page itself. It must keep the direct-page behaviour.
        Assert.True(state.GetProperty("signedIn").GetBoolean());
        Assert.False(state.GetProperty("viaPortal").GetBoolean());
    }
}
