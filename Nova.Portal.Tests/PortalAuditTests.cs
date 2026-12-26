using System.Net;
using System.Text.Json;

namespace Nova.Portal.Tests;

public class PortalAuditTests
{
    private static (PortalAuditService Audit, ManualClock Clock) NewAudit()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novaportal-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, "logs"));
        var clock = new ManualClock();
        return (new PortalAuditService(folder, clock), clock);
    }

    private static string[] Lines(PortalAuditService audit, ManualClock clock)
    {
        var path = audit.FileFor(clock.GetUtcNow());
        return File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>();
    }

    private static JsonElement Read(string line) => JsonDocument.Parse(line).RootElement;

    [Fact]
    public void SigninLineHasRequiredFields()
    {
        var (audit, clock) = NewAudit();

        audit.Signin(TestData.UserName, AccessKind.Domain, IPAddress.Parse(TestData.OwnAddress));

        var line = Read(Assert.Single(Lines(audit, clock)));
        Assert.Equal("signin", line.GetProperty("event").GetString());
        Assert.Equal(TestData.UserName, line.GetProperty("user").GetString());
        Assert.Equal("domain", line.GetProperty("kind").GetString());
        Assert.Equal(TestData.OwnAddress, line.GetProperty("remote").GetString());
        Assert.True(line.TryGetProperty("timeUtc", out _));
    }

    [Fact]
    public void RefusedLineHasRequiredFields()
    {
        var (audit, clock) = NewAudit();

        audit.Refused(TestData.UserName, AccessKind.None, IPAddress.Parse(TestData.OwnAddress));

        var line = Read(Assert.Single(Lines(audit, clock)));
        Assert.Equal("refused", line.GetProperty("event").GetString());
        Assert.Equal(TestData.UserName, line.GetProperty("user").GetString());
        Assert.Equal("none", line.GetProperty("kind").GetString());
        Assert.Equal(TestData.OwnAddress, line.GetProperty("remote").GetString());
    }

    [Fact]
    public void AccessChangedLineHasOldAndNewGroupNames()
    {
        var (audit, clock) = NewAudit();

        audit.AccessChanged(TestData.UserName, AccessKind.Domain, IPAddress.Parse(TestData.OwnAddress),
            new[] { "DOMAIN\\NovaOld" }, new[] { TestData.GroupName });

        var line = Read(Assert.Single(Lines(audit, clock)));
        Assert.Equal("access-changed", line.GetProperty("event").GetString());
        Assert.Equal("DOMAIN\\NovaOld", line.GetProperty("oldGroups")[0].GetString());
        Assert.Equal(TestData.GroupName, line.GetProperty("newGroups")[0].GetString());
    }

    [Fact]
    public void SignoutLineHasRequiredFields()
    {
        var (audit, clock) = NewAudit();

        audit.Signout(TestData.UserName, AccessKind.Emergency, IPAddress.Loopback);

        var line = Read(Assert.Single(Lines(audit, clock)));
        Assert.Equal("signout", line.GetProperty("event").GetString());
        Assert.Equal("emergency", line.GetProperty("kind").GetString());
    }

    [Fact]
    public void LineHasUtcTime()
    {
        var (audit, clock) = NewAudit();

        audit.Signin(TestData.UserName, AccessKind.Domain, IPAddress.Loopback);

        var line = Read(Assert.Single(Lines(audit, clock)));
        var text = line.GetProperty("timeUtc").GetString()!;
        Assert.EndsWith("Z", text);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, DateTime.Parse(text, null,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal));
    }

    [Fact]
    public void LineHasNoCookieTokenOrPassword()
    {
        var (audit, clock) = NewAudit();

        audit.Signin(TestData.UserName, AccessKind.Domain, IPAddress.Parse(TestData.OwnAddress));
        audit.AccessChanged(TestData.UserName, AccessKind.Domain, IPAddress.Parse(TestData.OwnAddress),
            Array.Empty<string>(), new[] { TestData.GroupName });

        var text = string.Join("\n", Lines(audit, clock)).ToLowerInvariant();
        Assert.DoesNotContain("nova.portal", text);
        Assert.DoesNotContain("password", text);
        Assert.DoesNotContain("cookie", text);
        Assert.DoesNotContain("bearer", text);
    }

    [Fact]
    public void FileIsJsonLinesPerDay()
    {
        var (audit, clock) = NewAudit();

        audit.Signin(TestData.UserName, AccessKind.Domain, IPAddress.Loopback);
        audit.Signout(TestData.UserName, AccessKind.Domain, IPAddress.Loopback);

        var lines = Lines(audit, clock);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith("audit-20261226.log", audit.FileFor(clock.GetUtcNow()));
        foreach (var line in lines) Assert.True(Read(line).TryGetProperty("event", out _));
    }

    [Fact]
    public void RefusedIsLimitedToOneLinePerMinute()
    {
        var (audit, clock) = NewAudit();

        audit.Refused(TestData.UserName, AccessKind.None, IPAddress.Parse(TestData.OwnAddress));
        audit.Refused(TestData.UserName, AccessKind.None, IPAddress.Parse(TestData.OwnAddress));
        audit.Refused(TestData.UserName, AccessKind.None, IPAddress.Parse(TestData.OwnAddress));

        Assert.Single(Lines(audit, clock));
    }

    [Fact]
    public void SuppressedCountAppearsInNextLine()
    {
        var (audit, clock) = NewAudit();
        var address = IPAddress.Parse(TestData.OwnAddress);

        audit.Refused(TestData.UserName, AccessKind.None, address);
        clock.Advance(TimeSpan.FromSeconds(10));
        audit.Refused(TestData.UserName, AccessKind.None, address);
        audit.Refused(TestData.UserName, AccessKind.None, address);
        clock.Advance(TimeSpan.FromSeconds(51));
        audit.Refused(TestData.UserName, AccessKind.None, address);

        var lines = Lines(audit, clock);
        Assert.Equal(2, lines.Length);
        Assert.Equal(0, Read(lines[0]).GetProperty("suppressed").GetInt32());
        Assert.Equal(2, Read(lines[1]).GetProperty("suppressed").GetInt32());
    }

    [Fact]
    public void DifferentUsersAreNotSuppressed()
    {
        var (audit, clock) = NewAudit();

        audit.Refused("DOMAIN\\UserOne", AccessKind.None, IPAddress.Loopback);
        audit.Refused("DOMAIN\\UserTwo", AccessKind.None, IPAddress.Loopback);

        Assert.Equal(2, Lines(audit, clock).Length);
    }

    [Fact]
    public void RetentionDeletesFilesOlderThan90Days()
    {
        var (audit, clock) = NewAudit();
        var old = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        File.WriteAllText(audit.FileFor(old), "{}");

        audit.Cleanup();

        Assert.False(File.Exists(audit.FileFor(old)));
        Assert.True(clock.GetUtcNow() > old);
    }

    [Fact]
    public void RetentionKeepsRecentFiles()
    {
        var (audit, clock) = NewAudit();
        var recent = clock.GetUtcNow().AddDays(-30);
        File.WriteAllText(audit.FileFor(recent), "{}");

        audit.Cleanup();

        Assert.True(File.Exists(audit.FileFor(recent)));
    }
}
