using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NovaCdr;

namespace NovaCdr.WebTests;

public class PasswordChangeTests
{
    private const string FakeKey = "this-is-a-fake-test-key-1234567890";
    private const string NewPassword = "brand new pass";

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task Change_Works_OldPasswordStopsWorking_NewWorks()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var oldLogin = await host.NewClient().PostAsJsonAsync("/api/login",
            new { password = TestHost.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);

        var newLogin = await host.NewClient().PostAsJsonAsync("/api/login",
            new { password = NewPassword });
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);
    }

    [Fact]
    public async Task WrongCurrentPassword_Returns403_GenericMessage_AndCountsTowardLimiter()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        for (var i = 0; i < LoginLimiter.MaxFailures; i++)
        {
            var wrong = await client.PostAsJsonAsync("/api/password",
                new { currentPassword = "wrong password", newPassword = NewPassword });
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
            Assert.Contains("Wrong password.", await wrong.Content.ReadAsStringAsync());
        }

        var limited = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = "wrong password", newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        var correctRefused = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.TooManyRequests, correctRefused.StatusCode);

        host.Clock.Advance(LoginLimiter.CoolOff + TimeSpan.FromSeconds(1));

        var ok = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task PortalKeyRequest_Returns403_AndChangesNothing()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await TestHost.StartAsync(setUp: true,
            configure: s => s.Security.PortalKeyHash = hash);
        var client = host.NewClient();
        client.DefaultRequestHeaders.Add(PortalKeyGate.HeaderName, FakeKey);

        var before = host.Settings.Current.PasswordHash;
        var response = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = NewPassword });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, host.Settings.Current.PasswordHash);
    }

    [Fact]
    public async Task Unsigned_Returns401()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var response = await host.NewClient().PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task NewPassword_TooShort_Returns400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        var before = host.Settings.Current.PasswordHash;

        var response = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = "short" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, host.Settings.Current.PasswordHash);
    }

    [Fact]
    public async Task NewPassword_TooLong_Returns400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        var before = host.Settings.Current.PasswordHash;

        var response = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = new string('a', 201) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, host.Settings.Current.PasswordHash);
    }

    [Fact]
    public async Task NewPassword_SameAsCurrent_Returns400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        var before = host.Settings.Current.PasswordHash;

        var response = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = TestHost.Password });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, host.Settings.Current.PasswordHash);
    }

    [Fact]
    public async Task NewPassword_EqualsBuiltInDefault_Returns400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        var before = host.Settings.Current.PasswordHash;

        var response = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = PasswordHasher.DefaultPassword });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, host.Settings.Current.PasswordHash);
    }

    [Fact]
    public async Task OtherSessionsEnd_CallerKeepsNewSession()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var caller = await host.SignedInClientAsync();
        var other = await host.SignedInClientAsync();

        var response = await caller.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await other.GetAsync("/api/calls?from=2026/12/05")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await caller.GetAsync("/api/calls?from=2026/12/05")).StatusCode);
    }

    [Fact]
    public async Task SettingsFile_ContainsNoPlainPassword_AndHashHasPbkdf2Format()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var fileText = await File.ReadAllTextAsync(Path.Combine(host.Folder, "settings.json"));
        Assert.DoesNotContain(TestHost.Password, fileText);
        Assert.DoesNotContain(NewPassword, fileText);

        var hash = host.Settings.Current.PasswordHash;
        var parts = hash.Split('$');
        Assert.Equal(4, parts.Length);
        Assert.Equal("pbkdf2-sha256", parts[0]);
        Assert.True(PasswordHasher.Verify(NewPassword, hash));
    }

    [Fact]
    public async Task Logs_ContainNoPasswordOrHash()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/password",
            new { currentPassword = TestHost.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Contains(host.Logs, line => line.Contains("Admin password changed"));

        var hash = host.Settings.Current.PasswordHash;
        foreach (var line in host.Logs)
        {
            Assert.DoesNotContain(TestHost.Password, line);
            Assert.DoesNotContain(NewPassword, line);
            Assert.DoesNotContain(hash, line);
        }
    }

    [Fact]
    public async Task NonJson_Returns415()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsync("/api/password",
            new StringContent("{\"currentPassword\":\"" + TestHost.Password +
                "\",\"newPassword\":\"" + NewPassword + "\"}",
                Encoding.UTF8, "text/plain"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task TheServedPage_HasTheChangePasswordCard()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var html = await host.NewClient().GetStringAsync("/");

        Assert.Contains("Change password", html);
        Assert.Contains("password-form", html);
        Assert.Contains("current-password", html);
        Assert.Contains("new-password", html);
    }
}
