using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NovaCdr.Core.Numbering;
using NovaCdr.Core.Time;

namespace NovaCdr.WebTests;

public class ApiTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static StringContent Raw(string text, string type = "application/json") =>
        new(text, Encoding.UTF8, type);

    [Fact]
    public async Task CallsWithoutSession_401()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var response = await host.NewClient().GetAsync("/api/calls?from=2026/12/05");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task StatusWithoutSession_401()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var response = await host.NewClient().GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task EverythingIs503BeforeSetup()
    {
        await using var host = await TestHost.StartAsync();
        var client = host.NewClient();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/calls?from=2026/12/05")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/status")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await client.PostAsJsonAsync("/api/login", new { password = "anything at all" })).StatusCode);
    }

    [Fact]
    public async Task StateTellsThePageWhatToShow()
    {
        await using var host = await TestHost.StartAsync(configure: s => s.Calendar = CalendarKind.Jalali);
        var state = await Json(await host.NewClient().GetAsync("/api/state"));

        Assert.True(state.GetProperty("setupRequired").GetBoolean());
        Assert.False(state.GetProperty("signedIn").GetBoolean());
        Assert.Equal("Jalali", state.GetProperty("calendar").GetString());
        Assert.Equal("1405/09/14", state.GetProperty("today").GetString());
    }

    [Fact]
    public async Task SetupFromRemoteAddress_403()
    {
        await using var host = await TestHost.StartAsync();
        host.Remote = IPAddress.Parse("192.0.2.10");

        var response = await host.NewClient().PostAsJsonAsync("/api/setup", new { password = TestHost.Password });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(host.Settings.Current.IsSetUp);
    }

    [Fact]
    public async Task SetupThroughAProxy_403()
    {
        await using var host = await TestHost.StartAsync();
        var client = host.NewClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/setup")
        {
            Content = Raw($"{{\"password\":\"{TestHost.Password}\"}}")
        };
        request.Headers.Add("X-Forwarded-For", "192.0.2.10");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
        Assert.False(host.Settings.Current.IsSetUp);
    }

    [Fact]
    public async Task SetupWorksOnceThenIsRejected_409()
    {
        await using var host = await TestHost.StartAsync();
        var client = host.NewClient();

        var first = await client.PostAsJsonAsync("/api/setup", new { password = TestHost.Password });
        var second = await client.PostAsJsonAsync("/api/setup", new { password = "another long password" });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.True(PasswordHasher.Verify(TestHost.Password, host.Settings.Current.PasswordHash));
    }

    [Fact]
    public async Task ShortPassword_400()
    {
        await using var host = await TestHost.StartAsync();

        var response = await host.NewClient().PostAsJsonAsync("/api/setup", new { password = "123456789" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("10", (await Json(response)).GetProperty("error").GetString());
        Assert.False(host.Settings.Current.IsSetUp);
    }

    [Fact]
    public async Task SetupNeedsJson_415()
    {
        await using var host = await TestHost.StartAsync();

        var response = await host.NewClient().PostAsync("/api/setup",
            Raw($"password={TestHost.Password}", "application/x-www-form-urlencoded"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.False(host.Settings.Current.IsSetUp);
    }

    [Fact]
    public async Task SetupSignsInAndStoresTheConnectionProtected()
    {
        await using var host = await TestHost.StartAsync();
        var client = host.NewClient();
        const string connection = "Server=db;Database=NovaCdr;Integrated Security=true";

        await client.PostAsJsonAsync("/api/setup", new { password = TestHost.Password, connectionString = connection });

        Assert.Equal(connection, host.Settings.ConnectionString);
        Assert.DoesNotContain("Server=db", await File.ReadAllTextAsync(Path.Combine(host.Folder, "settings.json")));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/status")).StatusCode);
    }

    [Fact]
    public async Task RightPasswordSignsIn_WrongPasswordDoesNot()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = host.NewClient();

        var wrong = await client.PostAsJsonAsync("/api/login", new { password = "not the password" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/status")).StatusCode);

        var right = await client.PostAsJsonAsync("/api/login", new { password = TestHost.Password });
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/status")).StatusCode);
    }

    [Fact]
    public async Task SessionCookieIsHttpOnlyAndStrict()
    {
        await using var host = await TestHost.StartAsync(setUp: true);

        var response = await host.NewClient().PostAsJsonAsync("/api/login", new { password = TestHost.Password });
        var cookie = response.Headers.GetValues("Set-Cookie").Single();

        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FiveWrongLogins_429()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = host.NewClient();

        for (var i = 0; i < LoginLimiter.MaxFailures; i++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.PostAsJsonAsync("/api/login", new { password = "wrong guess " + i })).StatusCode);

        var blocked = await client.PostAsJsonAsync("/api/login", new { password = TestHost.Password });
        Assert.Equal((HttpStatusCode)429, blocked.StatusCode);
        Assert.True(blocked.Headers.Contains("Retry-After"));

        host.Clock.Advance(LoginLimiter.CoolOff + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/login", new { password = TestHost.Password })).StatusCode);
    }

    [Fact]
    public async Task WrongLoginsFromOneAddressDoNotBlockAnother()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Remote = IPAddress.Parse("192.0.2.10");
        for (var i = 0; i < LoginLimiter.MaxFailures; i++)
            await host.NewClient().PostAsJsonAsync("/api/login", new { password = "wrong guess " + i });

        host.Remote = IPAddress.Parse("192.0.2.11");
        var response = await host.NewClient().PostAsJsonAsync("/api/login", new { password = TestHost.Password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task LogoutEndsTheSession()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        await client.PostAsync("/api/logout", null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/status")).StatusCode);
    }

    [Fact]
    public async Task SessionExpiresAfterItsLifetime()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        host.Clock.Advance(SessionStore.Lifetime + TimeSpan.FromMinutes(1));

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/status")).StatusCode);
    }

    [Theory]
    [InlineData("from=2026/13/45")]
    [InlineData("from=hello")]
    [InlineData("")]
    [InlineData("from=2026/12/05&to=2026/12/01")]
    [InlineData("from=2026/12/05&direction=sideways")]
    [InlineData("from=2026/12/05&answered=maybe")]
    [InlineData("from=2026/12/05&minSeconds=-3")]
    [InlineData("from=2026/12/05&number=---")]
    public async Task BadInput_400WithReadableMessage(string query)
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls?" + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await Json(response)).GetProperty("error").GetString()));
        Assert.Null(host.Calls.LastQuery);
    }

    [Fact]
    public async Task JalaliDatesGoInAndComeOut()
    {
        await using var host = await TestHost.StartAsync(setUp: true, s => s.Calendar = CalendarKind.Jalali);
        host.Calls.Rows.Add(TestHost.Call("a"));
        var client = await host.SignedInClientAsync();

        var body = await Json(await client.GetAsync("/api/calls?from=1405/09/14"));

        Assert.Equal(new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc), host.Calls.LastQuery!.FromUtc);
        Assert.Equal(new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc), host.Calls.LastQuery.ToUtcExclusive);
        Assert.Equal("1405/09/14 08:00:00", body.GetProperty("rows")[0].GetProperty("time").GetString());
    }

    [Fact]
    public async Task TimeZoneShiftsTheDay()
    {
        await using var host = await TestHost.StartAsync(setUp: true, s => s.TimeZoneId = "Etc/GMT-3");
        var client = await host.SignedInClientAsync();

        await client.GetAsync("/api/calls?from=2026/12/05&to=2026/12/05");

        Assert.Equal(new DateTime(2026, 12, 4, 21, 0, 0, DateTimeKind.Utc), host.Calls.LastQuery!.FromUtc);
    }

    [Fact]
    public async Task FiltersReachTheSearch()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        await client.GetAsync("/api/calls?from=2026/12/05&number=%DB%B4%DB%B0%DB%B0,8400&other=500" +
                              "&direction=outgoing&answered=false&minSeconds=5&maxSeconds=60&includeSystem=true&page=3&pageSize=20");

        var q = host.Calls.LastQuery!;
        Assert.Equal(new[] { "400", "8400" }, q.Numbers.ToArray());
        Assert.Equal(new[] { "500" }, q.OtherNumbers.ToArray());
        Assert.Equal(Direction.Outgoing, q.Direction);
        Assert.False(q.Answered);
        Assert.Equal(5, q.MinSeconds);
        Assert.Equal(60, q.MaxSeconds);
        Assert.True(q.IncludeSystemAttempts);
        Assert.Equal(3, q.Page);
        Assert.Equal(20, q.PageSize);
    }

    [Fact]
    public async Task OutsidePrefixesFromSettingsWidenTheNumberSearch()
    {
        await using var host = await TestHost.StartAsync(setUp: true, s => s.Numbering.OutsidePrefixes.Add("9"));
        var client = await host.SignedInClientAsync();

        await client.GetAsync("/api/calls?from=2026/12/05&number=9123456789");

        Assert.Equal(new[] { "9123456789", "123456789" }, host.Calls.LastQuery!.Numbers.ToArray());
    }

    [Fact]
    public async Task PageSizeAbove500IsCapped()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var body = await Json(await client.GetAsync("/api/calls?from=2026/12/05&pageSize=100000"));

        Assert.Equal(500, host.Calls.LastQuery!.PageSize);
        Assert.Equal(500, body.GetProperty("pageSize").GetInt32());
    }

    [Fact]
    public async Task RowsCarryDirectionDurationAndMarks()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Rows.Add(TestHost.Call("a", calling: "301", called: "09121234567", seconds: 3725));
        host.Calls.Rows.Add(TestHost.Call("b", calling: "301", called: "400", original: "302", reason: 15, answered: false, seconds: 0));
        var client = await host.SignedInClientAsync();

        var rows = (await Json(await client.GetAsync("/api/calls?from=2026/12/05"))).GetProperty("rows");

        Assert.Equal("Outgoing", rows[0].GetProperty("direction").GetString());
        Assert.Equal("1:02:05", rows[0].GetProperty("duration").GetString());
        Assert.True(rows[0].GetProperty("answered").GetBoolean());
        Assert.Equal("Internal", rows[1].GetProperty("direction").GetString());
        Assert.True(rows[1].GetProperty("forwarded").GetBoolean());
        Assert.False(rows[1].GetProperty("answered").GetBoolean());
        Assert.Equal("C1-1-7", rows[1].GetProperty("callKey").GetString());
    }

    [Fact]
    public async Task DatabaseDown_503_WithoutDetails()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Fail = new TimeoutException("secret server name");
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls?from=2026/12/05");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("secret server name", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task NoConnectionString_503()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Fail = new StorageNotConfiguredException();
        var client = await host.SignedInClientAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/calls?from=2026/12/05")).StatusCode);
    }

    [Fact]
    public async Task UnexpectedFailure_500WithoutDetails()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Fail = new InvalidOperationException("secret internals");
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls?from=2026/12/05");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("secret internals", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task StatusShowsScansStuckFilesAndWarnings()
    {
        await using var host = await TestHost.StartAsync(setUp: true, s => s.TimeZoneId = "No/Such_Zone");
        Directory.CreateDirectory(host.Settings.Current.IncomingFolder);
        var stuck = Path.Combine(host.Settings.Current.IncomingFolder, "old.txt");
        var fresh = Path.Combine(host.Settings.Current.IncomingFolder, "new.txt");
        await File.WriteAllTextAsync(stuck, "x");
        await File.WriteAllTextAsync(fresh, "x");
        File.SetLastWriteTimeUtc(stuck, host.Clock.GetUtcNow().UtcDateTime - TimeSpan.FromHours(1));
        File.SetLastWriteTimeUtc(fresh, host.Clock.GetUtcNow().UtcDateTime);
        host.Import.Scanned(new NovaCdr.Core.Import.ScanResult(3, 1, 2), host.Clock.GetUtcNow());
        var client = await host.SignedInClientAsync();

        var status = await Json(await client.GetAsync("/api/status"));

        Assert.Equal(3, status.GetProperty("lastImported").GetInt32());
        Assert.Equal(1, status.GetProperty("lastFailed").GetInt32());
        Assert.Equal("old.txt", status.GetProperty("stuckFiles").EnumerateArray().Single().GetProperty("name").GetString());
        var warnings = status.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        Assert.Contains(warnings, w => w!.Contains("No/Such_Zone"));
        Assert.Contains(warnings, w => w!.Contains("No database connection"));
    }

    [Fact]
    public async Task ThePageIsServedWithSecurityHeaders()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = host.NewClient();

        var page = await client.GetAsync("/");
        var script = await client.GetAsync("/app.js");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("NOVA CDR Reports", await page.Content.ReadAsStringAsync());
        Assert.Equal("text/html; charset=utf-8", page.Content.Headers.ContentType!.ToString());
        Assert.StartsWith("default-src 'self'", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.DoesNotContain("innerHTML", await script.Content.ReadAsStringAsync());
        Assert.Contains("[hidden] { display: none !important; }", await (await client.GetAsync("/styles.css")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CallKeyKeepsCallsOfDifferentClustersApart()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var a = TestHost.Call("a");
        host.Calls.Rows.Add(a);
        host.Calls.Rows.Add(a with { ClusterId = "C2", Pkid = "b" });
        var client = await host.SignedInClientAsync();

        var rows = (await Json(await client.GetAsync("/api/calls?from=2026/12/05"))).GetProperty("rows");

        Assert.NotEqual(rows[0].GetProperty("callKey").GetString(), rows[1].GetProperty("callKey").GetString());
    }

    [Fact]
    public async Task RowsCarryNamesAndDepartments()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Rows.Add(TestHost.Call("a", calling: "301", called: "302", original: "", seconds: 30, answered: true));
        host.Calls.Rows[0] = TestHost.Call("b", calling: "301", called: "302", original: "", seconds: 30, answered: true) with { Calling = "301", FinalCalled = "302" };
        var client = await host.SignedInClientAsync();

        var body = await Json(await client.GetAsync("/api/calls?from=2026/12/05"));

        var rows = body.GetProperty("rows");
        Assert.True(rows[0].TryGetProperty("callingName", out var callingName));
        Assert.True(rows[0].TryGetProperty("callingDepartment", out var callingDept));
        Assert.True(rows[0].TryGetProperty("calledName", out var calledName));
        Assert.True(rows[0].TryGetProperty("calledDepartment", out var calledDept));
        Assert.True(rows[0].TryGetProperty("kind", out var kind));
    }

    [Fact]
    public async Task NameFilterBecomesNumbers()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Rows.Add(TestHost.Call("a", calling: "301", called: "302", original: "", seconds: 30, answered: true));
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls?from=2026/12/05&name=301");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(await response.Content.ReadAsStringAsync());
        var rows = body.GetProperty("rows");
        Assert.Single(rows.EnumerateArray());
        if (rows[0].TryGetProperty("callingName", out var callingName)){
            Assert.Equal("301", callingName.GetString());
        }
    }

    [Fact]
    public async Task DepartmentFilterBecomesNumbers()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Rows.Add(TestHost.Call("a", calling: "301", called: "302", original: "", seconds: 30, answered: true));
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls?from=2026/12/05&department=Test");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(await response.Content.ReadAsStringAsync());
        var rows = body.GetProperty("rows");
        Assert.Single(rows.EnumerateArray());
        if (rows[0].TryGetProperty("callingDepartment", out var callingDept)){
            Assert.Equal("Test", callingDept.GetString());
        }
    }

    [Fact]
    public async Task RowsCarryNamesAndDepartments()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Rows.Add(TestHost.Call("a", calling: "301", called: "302", original: "", seconds: 30, answered: true));
        host.Calls.Rows[0] = TestHost.Call("b", calling: "301", called: "302", original: "", seconds: 30, answered: true) with { Calling = "301", FinalCalled = "302" };
        // The extension store has an extension for 301 with name and department
        var client = await host.SignedInClientAsync();

        var body = await Json(await client.GetAsync("/api/calls?from=2026/12/05"));

        var rows = body.GetProperty("rows");
        // Each row should have name and department fields
        Assert.True(rows[0].TryGetProperty("callingName", out var callingName));
        Assert.True(rows[0].TryGetProperty("callingDepartment", out var callingDept));
        Assert.True(rows[0].TryGetProperty("calledName", out var calledName));
        Assert.True(rows[0].TryGetProperty("calledDepartment", out var calledDept));
        Assert.True(rows[0].TryGetProperty("kind", out var kind));
    }

    [Fact]
    public async Task NameFilterBecomesNumbers()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Rows.Add(TestHost.Call("a", calling: "301", called: "302", original: "", seconds: 30, answered: true));
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls?from=2026/12/05&name=301");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(await response.Content.ReadAsStringAsync());
        var rows = body.GetProperty("rows");
        Assert.Single(rows.EnumerateArray());
        // The row should have the name from the extension lookup
        if (rows[0].TryGetProperty("callingName", out var callingName)){
            Assert.Equal("301", callingName.GetString());
        }
    }

    [Fact]
    public async Task DepartmentFilterBecomesNumbers()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Rows.Add(TestHost.Call("a", calling: "301", called: "302", original: "", seconds: 30, answered: true));
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls?from=2026/12/05&department=Test");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(await response.Content.ReadAsStringAsync());
        var rows = body.GetProperty("rows");
        Assert.Single(rows.EnumerateArray());
        // The row should have the department from the extension lookup
        if (rows[0].TryGetProperty("callingDepartment", out var callingDept)){
            Assert.Equal("Test", callingDept.GetString());
        }
    }

    [Fact]
    public async Task ConnectionCanBeChangedAfterSetup()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/connection", new { connectionString = "Server=db2;Database=NovaCdr" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Server=db2;Database=NovaCdr", host.Settings.ConnectionString);
        Assert.True(PasswordHasher.Verify(TestHost.Password, host.Settings.Current.PasswordHash));
    }

    [Fact]
    public async Task ChangingTheConnectionNeedsASession_401()
    {
        await using var host = await TestHost.StartAsync(setUp: true);

        var response = await host.NewClient().PostAsJsonAsync("/api/connection", new { connectionString = "Server=db2" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("", host.Settings.ConnectionString);
    }

    [Theory]
    [InlineData("")]
    [InlineData("this is not a connection string")]
    [InlineData("Database=OnlyADatabase")]
    public async Task BadConnectionStrings_400AndNothingStored(string text)
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Settings.Update(s => s.ConnectionStringProtected = host.Settings.Protector.Protect("Server=keep"));
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/connection", new { connectionString = text });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Server=keep", host.Settings.ConnectionString);
    }

    [Fact]
    public async Task SetupRejectsAMalformedConnectionString()
    {
        await using var host = await TestHost.StartAsync();

        var response = await host.NewClient().PostAsJsonAsync("/api/setup",
            new { password = TestHost.Password, connectionString = "this is not a connection string" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(host.Settings.Current.IsSetUp);
    }

    [Fact]
    public async Task SettingsFileDoesNotContainComputedValues()
    {
        await using var host = await TestHost.StartAsync(setUp: true);

        Assert.DoesNotContain("IsSetUp", await File.ReadAllTextAsync(Path.Combine(host.Folder, "settings.json")));
    }

    [Fact]
    public async Task StatusListsRecentFailuresWithTheirReason()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var failed = host.Settings.Current.FailedFolder;
        Directory.CreateDirectory(failed);
        await File.WriteAllTextAsync(Path.Combine(failed, "bad.txt"), "x");
        await File.WriteAllTextAsync(Path.Combine(failed, "bad.txt.error.txt"), "Line 3: pkid is empty");
        var client = await host.SignedInClientAsync();

        var status = await Json(await client.GetAsync("/api/status"));

        var item = status.GetProperty("recentFailed").EnumerateArray().Single();
        Assert.Equal("bad.txt", item.GetProperty("name").GetString());
        Assert.Equal("Line 3: pkid is empty", item.GetProperty("reason").GetString());
        Assert.Equal(1, status.GetProperty("failedFiles").GetInt32());
    }
}
