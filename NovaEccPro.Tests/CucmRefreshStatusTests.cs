using Xunit;
using NovaEccPro;
using NovaEccPro.Web;
using System;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies the in-memory status of the last AXL directory refresh: empty before the first
/// refresh, outcome ok/empty/failed, row count, UTC time, and a short redacted reason.
/// </summary>
public class CucmRefreshStatusTests
{
    private const string AxlSecret = "S3cretPass!";
    private const string UdsSecret = "UdsSecret9";
    private const string BasicToken = "dXNlcjpwYXNz";
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 26, 10, 30, 0, TimeSpan.Zero);

    private static CucmSettings Settings() => new()
    {
        AxlEnabled = true,
        AxlHost = "cucm.example",
        AxlPassword = AxlSecret,
        UdsPassword = UdsSecret
    };

    [Fact]
    public void BeforeFirstRefresh_SnapshotIsEmpty()
    {
        var status = new CucmRefreshStatus();

        var snapshot = status.Snapshot();

        Assert.Null(snapshot.LastRefreshUtc);
        Assert.Null(snapshot.Result);
        Assert.Equal(0, snapshot.Rows);
        Assert.Equal(string.Empty, snapshot.Reason);
    }

    [Fact]
    public void RecordSuccess_SetsOkRowsTimeAndEmptyReason()
    {
        var status = new CucmRefreshStatus();

        status.Record(new CucmRefreshResult(true, 12, "Loaded 12 rows into the directory snapshot."), Settings(), FixedNow);

        var snapshot = status.Snapshot();
        Assert.Equal(FixedNow, snapshot.LastRefreshUtc);
        Assert.Equal("ok", snapshot.Result);
        Assert.Equal(12, snapshot.Rows);
        Assert.Equal(string.Empty, snapshot.Reason);
    }

    [Fact]
    public void RecordEmpty_SetsEmptyResultAndReason()
    {
        var status = new CucmRefreshStatus();

        status.Record(new CucmRefreshResult(false, 0,
            "AXL refresh returned no rows; the previous directory snapshot is kept.",
            200, "Empty", "0 rows"), Settings(), FixedNow);

        var snapshot = status.Snapshot();
        Assert.Equal(FixedNow, snapshot.LastRefreshUtc);
        Assert.Equal("empty", snapshot.Result);
        Assert.Equal(0, snapshot.Rows);
        Assert.Equal("0 rows", snapshot.Reason);
    }

    [Fact]
    public void RecordFailure_SetsFailedAndReason()
    {
        var status = new CucmRefreshStatus();

        status.Record(new CucmRefreshResult(false, 0,
            "AXL refresh failed: HTTP 500 Internal Server Error",
            500, null, "Internal Server Error"), Settings(), FixedNow);

        var snapshot = status.Snapshot();
        Assert.Equal("failed", snapshot.Result);
        Assert.Equal(0, snapshot.Rows);
        Assert.Contains("Internal Server Error", snapshot.Reason);
    }

    [Fact]
    public void RecordFailure_ReasonIsRedactedAndShort()
    {
        var text = $"connect https://bob:{AxlSecret}@cucm.example:8443/axl/ password {AxlSecret} " +
                   $"uds {UdsSecret} Authorization: Basic {BasicToken} " + new string('x', 400);
        var status = new CucmRefreshStatus();

        status.Record(new CucmRefreshResult(false, 0, "AXL refresh failed: " + text, 500, null, text), Settings(), FixedNow);

        var reason = status.Snapshot().Reason;
        Assert.DoesNotContain(AxlSecret, reason);
        Assert.DoesNotContain(UdsSecret, reason);
        Assert.DoesNotContain(BasicToken, reason);
        Assert.DoesNotContain("bob:", reason);
        Assert.Contains("://***@", reason);
        Assert.True(reason.Length <= 201, $"Reason length was {reason.Length}.");
        Assert.EndsWith("…", reason);
    }

    [Fact]
    public void Record_CalledAgain_KeepsOnlyTheLastRefresh()
    {
        var status = new CucmRefreshStatus();
        status.Record(new CucmRefreshResult(false, 0, "failed", 500, null, "boom"), Settings(), FixedNow);

        var later = FixedNow.AddMinutes(5);
        status.Record(new CucmRefreshResult(true, 3, "ok"), Settings(), later);

        var snapshot = status.Snapshot();
        Assert.Equal(later, snapshot.LastRefreshUtc);
        Assert.Equal("ok", snapshot.Result);
        Assert.Equal(3, snapshot.Rows);
        Assert.Equal(string.Empty, snapshot.Reason);
    }
}
