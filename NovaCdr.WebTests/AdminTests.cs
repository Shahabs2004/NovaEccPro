using System.Net;
using NovaCdr.Core.Import;
using NovaCdr.Core.Time;

namespace NovaCdr.WebTests;

public class AdminTests
{
    [Fact]
    public void HashRoundTripsAndRejectsOtherPasswords()
    {
        var hash = PasswordHasher.Hash("a long enough password");

        Assert.True(PasswordHasher.Verify("a long enough password", hash));
        Assert.False(PasswordHasher.Verify("A long enough password", hash));
        Assert.False(PasswordHasher.Verify(null, hash));
        Assert.NotEqual(hash, PasswordHasher.Hash("a long enough password")); // salted
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain text")]
    [InlineData("pbkdf2-sha256$5$AAAA$AAAA")]
    [InlineData("pbkdf2-sha256$210000$not base64!$AAAA")]
    [InlineData("md5$210000$AAAA$AAAA")]
    public void DamagedHashNeverMatches(string stored) =>
        Assert.False(PasswordHasher.Verify("anything", stored));

    [Fact]
    public void DefaultPasswordIsAcceptedWhenNoHashIsStored()
    {
        Assert.True(PasswordHasher.Verify("P@ssw0rd", ""));
        Assert.False(PasswordHasher.Verify("not the default", ""));
        Assert.False(new AppSettings().IsSetUp);
    }

    [Fact]
    public void SettingsStartNeutralAndSurviveARestart()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novacdr-set-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(folder, "settings.json");
            var first = new SettingsStore(path, new FakeProtector());
            Assert.Empty(first.Current.Numbering.OutsidePrefixes);
            Assert.Empty(first.Current.Numbering.SystemNumbers);
            Assert.Equal(8090, first.Current.Port);
            Assert.Equal(CalendarKind.Gregorian, first.Current.Calendar);
            Assert.Equal(Path.Combine(folder, "Incoming"), first.Current.IncomingFolder);

            first.Update(s =>
            {
                s.Calendar = CalendarKind.Jalali;
                s.Numbering.OutsidePrefixes.Add("0");
                s.ConnectionStringProtected = first.Protector.Protect("Server=x");
            });

            var second = new SettingsStore(path, new FakeProtector());
            Assert.Equal(CalendarKind.Jalali, second.Current.Calendar);
            Assert.Equal(new[] { "0" }, second.Current.Numbering.OutsidePrefixes.ToArray());
            Assert.Equal("Server=x", second.ConnectionString);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void ConnectionProtectedOnAnotherMachineReadsAsEmpty()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novacdr-set-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(Path.Combine(folder, "settings.json"), new FakeProtector());
            store.Update(s => s.ConnectionStringProtected = "AAAA-from-another-machine");

            Assert.Equal("", store.ConnectionString);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void BrokenSettingsFileIsReportedNotReplaced()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novacdr-set-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{ not json");

            Assert.Throws<InvalidDataException>(() => new SettingsStore(path, new FakeProtector()));
            Assert.Equal("{ not json", File.ReadAllText(path));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void LimiterBlocksAfterFiveFailuresAndForgetsAfterTheCoolOff()
    {
        var clock = new ManualClock();
        var limiter = new LoginLimiter(clock);
        var key = LoginLimiter.KeyFor(IPAddress.Parse("192.0.2.1"));

        for (var i = 0; i < 4; i++) limiter.Failed(key);
        Assert.Null(limiter.WaitFor(key));

        limiter.Failed(key);
        Assert.NotNull(limiter.WaitFor(key));

        clock.Advance(LoginLimiter.CoolOff + TimeSpan.FromSeconds(1));
        Assert.Null(limiter.WaitFor(key));
    }

    [Fact]
    public void MappedIpv4AddressesShareOneKey() =>
        Assert.Equal(
            LoginLimiter.KeyFor(IPAddress.Parse("192.0.2.1")),
            LoginLimiter.KeyFor(IPAddress.Parse("192.0.2.1").MapToIPv6()));

    [Fact]
    public async Task ScansNeverOverlap()
    {
        var running = 0;
        var most = 0;
        var runs = 0;
        var runner = new ImportRunner(async ct =>
        {
            var now = Interlocked.Increment(ref running);
            most = Math.Max(most, now);
            await Task.Delay(30, ct);
            Interlocked.Decrement(ref running);
            Interlocked.Increment(ref runs);
            return new ScanResult(1, 0, 0);
        }, new ImportStatus(), TimeProvider.System);

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => runner.RunOnceAsync(CancellationToken.None)));

        Assert.Equal(1, most);
        Assert.Equal(6, runs);
    }

    [Fact]
    public async Task AFailedScanIsRecordedAndTheNextOneRuns()
    {
        var attempt = 0;
        var status = new ImportStatus();
        var runner = new ImportRunner(_ =>
        {
            if (++attempt == 1) throw new IOException("disk gone");
            return Task.FromResult<ScanResult?>(new ScanResult(2, 0, 0));
        }, status, new ManualClock());

        await runner.RunOnceAsync(CancellationToken.None);
        Assert.Equal("disk gone", status.Snapshot().LastError);

        await runner.RunOnceAsync(CancellationToken.None);
        var after = status.Snapshot();
        Assert.Null(after.LastError);
        Assert.Equal(2, after.TotalImported);
    }

    [Fact]
    public async Task UnconfiguredServiceReportsNotConfigured()
    {
        var status = new ImportStatus();
        var runner = new ImportRunner(_ => Task.FromResult<ScanResult?>(null), status, new ManualClock());

        await runner.RunOnceAsync(CancellationToken.None);

        Assert.False(status.Snapshot().Configured);
        Assert.NotNull(status.Snapshot().LastScanUtc);
    }

    [Fact]
    public async Task CancellationStopsTheRunner()
    {
        using var cts = new CancellationTokenSource();
        var runner = new ImportRunner(async ct =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        }, new ImportStatus(), TimeProvider.System);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunOnceAsync(cts.Token));
    }
}
