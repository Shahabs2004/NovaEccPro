using Xunit;
using NovaEccPro.Web;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies RequestLog.SetCalledName updates the record and preserves
/// the insertion order (newest first).
/// </summary>
public class RequestLogTests
{
    [Fact]
    public void SetCalledName_ReplacesNodeValueInPlace()
    {
        var log = new RequestLog();

        var r1 = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "1", "2", null, "Caller", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var r2 = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "3", "4", null, "Caller2", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        // After adding 2 records with AddFirst, the most recently added (r2) is at position 0.
        var snapshot = log.Snapshot();
        Assert.Equal(2, snapshot.Length);
        // r2 (newest) at position 0, r1 at position 1

        // Update r2 (the newest, at position 0).
        log.SetCalledName(r2.Id, "CalledNameForR2", "Axl");

        snapshot = log.Snapshot();
        // Length should be preserved at 2.
        Assert.Equal(2, snapshot.Length);
        // r2 at position 0 should have the new CalledName.
        Assert.Equal("CalledNameForR2", snapshot[0].CalledName);
        Assert.Equal(r2.Id, snapshot[0].Id);
        Assert.Equal("Axl", snapshot[0].CalledNameSource);
        // r1 at position 1 should be unchanged.
        Assert.Equal("Caller", snapshot[1].Name);
        Assert.Equal("1", snapshot[1].CallerNumber);
        Assert.Equal("2", snapshot[1].CalledNumber);
    }

    [Fact]
    public void SetCalledName_UpdatesNewestRecord_CalledNameSet()
    {
        var log = new RequestLog();

        var first = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "1", "2", null, "Caller", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var second = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "3", "4", null, "Caller2", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var third = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "5", "6", null, "Caller3", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        // Update the newest (third) record.
        log.SetCalledName(third.Id, "CalledForThird", "Axl");

        var after = log.Snapshot();
        // The record with Id=third should have CalledName set.
        var thirdRecord = after.First(r => r.Id == third.Id);
        Assert.Equal("CalledForThird", thirdRecord.CalledName);
        Assert.Equal("Axl", thirdRecord.CalledNameSource);
    }

    [Fact]
    public void SetCalledName_UpdatesMiddleRecord_CalledNameSet()
    {
        var log = new RequestLog();

        var first = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "1", "2", null, "Caller", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var second = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "3", "4", null, "Caller2", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var third = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "5", "6", null, "Caller3", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        // Update the middle (second) record.
        log.SetCalledName(second.Id, "CalledForSecond", "PhoneBook");

        var after = log.Snapshot();
        // The record with Id=second should have CalledName set.
        var secondRecord = after.First(r => r.Id == second.Id);
        Assert.Equal("CalledForSecond", secondRecord.CalledName);
        Assert.Equal("PhoneBook", secondRecord.CalledNameSource);
    }

    [Fact]
    public void SetCalledName_UpdatesOldestRecord_CalledNameSet()
    {
        var log = new RequestLog();

        var first = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "1", "2", null, "Caller", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var second = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "3", "4", null, "Caller2", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var third = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "5", "6", null, "Caller3", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        // Update the oldest (first) record.
        log.SetCalledName(first.Id, "CalledForFirst", "PhoneBook");

        var after = log.Snapshot();
        // The record with Id=first should have CalledName set.
        var firstRecord = after.First(r => r.Id == first.Id);
        Assert.Equal("CalledForFirst", firstRecord.CalledName);
        Assert.Equal("PhoneBook", firstRecord.CalledNameSource);
    }

    [Fact]
    public void SetCalledName_OrderPreserved_AfterMultipleUpdates()
    {
        var log = new RequestLog();

        var a = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "1", "2", null, "Caller", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var b = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "3", "4", null, "Caller2", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var c = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "5", "6", null, "Caller3", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        // Update the newest (c) record first.
        log.SetCalledName(c.Id, "CalledC", "Axl");

        var snapshot = log.Snapshot();
        // All 3 records should be present.
        Assert.Equal(3, snapshot.Length);
        // c should have CalledName set.
        var cRecord = snapshot.First(r => r.Id == c.Id);
        Assert.Equal("CalledC", cRecord.CalledName);
        Assert.Equal("Axl", cRecord.CalledNameSource);

        // Update the middle (b) record.
        log.SetCalledName(b.Id, "CalledB", "Uds");

        snapshot = log.Snapshot();
        // All 3 records should still be present.
        Assert.Equal(3, snapshot.Length);
        // b should have CalledName set.
        var bRecord = snapshot.First(r => r.Id == b.Id);
        Assert.Equal("CalledB", bRecord.CalledName);
        Assert.Equal("Uds", bRecord.CalledNameSource);

        // Update the oldest (a) record.
        log.SetCalledName(a.Id, "CalledA", "PhoneBook");

        snapshot = log.Snapshot();
        // All 3 records should still be present.
        Assert.Equal(3, snapshot.Length);
        // a should have CalledName set.
        var aRecord = snapshot.First(r => r.Id == a.Id);
        Assert.Equal("CalledA", aRecord.CalledName);
        Assert.Equal("PhoneBook", aRecord.CalledNameSource);

        // Verify all 3 records are still present (no duplicates, no losses).
        // Count records with each Id - should be exactly 1 each.
        var countA = snapshot.Count(r => r.Id == a.Id);
        var countB = snapshot.Count(r => r.Id == b.Id);
        var countC = snapshot.Count(r => r.Id == c.Id);
        Assert.Equal(1, countA);
        Assert.Equal(1, countB);
        Assert.Equal(1, countC);

        // All CalledName should be non-null since all records were updated.
        Assert.NotNull(cRecord.CalledName);
        Assert.NotNull(bRecord.CalledName);
        Assert.NotNull(aRecord.CalledName);
        // All CalledNameSource should be non-null.
        Assert.NotNull(cRecord.CalledNameSource);
        Assert.NotNull(bRecord.CalledNameSource);
        Assert.NotNull(aRecord.CalledNameSource);
    }

    [Fact]
    public void SetCalledName_UpdatesFirstRecordInPlace()
    {
        var log = new RequestLog();

        var first = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "1", "2", null, "Caller", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        log.SetCalledName(first.Id, "CalledForFirst", "PhoneBook");

        var snapshot = log.Snapshot();
        // Single record - should be at position 0.
        Assert.Single(snapshot);
        Assert.Equal("CalledForFirst", snapshot[0].CalledName);
        Assert.Equal("PhoneBook", snapshot[0].CalledNameSource);
    }

    [Fact]
    public void SetCalledName_KeepsEveryRecordInItsOriginalPosition()
    {
        var log = new RequestLog();

        var oldest = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "1", "2", null, "Caller", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var middle = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "3", "4", null, "Caller2", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var newest = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "5", "6", null, "Caller3", null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        // Newest first: newest, middle, oldest.
        var before = log.Snapshot().Select(r => r.Id).ToArray();
        Assert.Equal(new[] { newest.Id, middle.Id, oldest.Id }, before);

        log.SetCalledName(middle.Id, "CalledMiddle", "Axl");
        log.SetCalledName(oldest.Id, "CalledOldest", "PhoneBook");

        var after = log.Snapshot();
        Assert.Equal(before, after.Select(r => r.Id).ToArray());
        Assert.Equal("CalledMiddle", after[1].CalledName);
        Assert.Equal("CalledOldest", after[2].CalledName);
    }

    [Fact]
    public void SetCallerName_LateNameFromTheQueue_CountsTheRecordAsFound()
    {
        var log = new RequestLog();

        // The request path could not name the caller, so the record is added unnamed.
        var record = log.Add(new RequestRecord(
            0, DateTimeOffset.UtcNow, "5551200", "5551300", null, null, null, null,
            "Permit", "continue", null, false, 1.0, "127.0.0.1", 200, null, "", ""));

        var before = log.GetStats();
        Assert.Equal(0, before.Found);
        Assert.Equal(1, before.NotFound);

        // The background queue resolves the caller name afterwards.
        log.SetCallerName(record.Id, "Resolved Caller");

        var after = log.GetStats();
        Assert.Equal(1, after.Found);
        Assert.Equal(0, after.NotFound);
        Assert.Equal("Resolved Caller", log.Snapshot().Single().Name);

        // A second update must not count the same record twice.
        log.SetCallerName(record.Id, "Resolved Caller Again");
        Assert.Equal(1, log.GetStats().Found);
    }

    [Fact]
    public void SetCalledName_DoesNothingForMissingRecord()
    {
        var log = new RequestLog();
        log.SetCalledName(999, "Missing", "PhoneBook");

        // No records added, so snapshot is empty.
        Assert.Empty(log.Snapshot());
    }
}