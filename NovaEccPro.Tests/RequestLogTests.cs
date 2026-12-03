using Xunit;
using NovaEccPro.Web;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies RequestLog.SetCalledName updates the record in place and preserves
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

        // At this point: r2 was added second, so with AddFirst, r2 is at head (position 0).
        // r1 was added first, so it's at position 1.
        var snapshot = log.Snapshot();
        Assert.Equal(2, snapshot.Length);
        // r2 (newest, added second) is at position 0, r1 at position 1
        Assert.Equal(r2.Id, snapshot[0].Id);
        Assert.Equal(r1.Id, snapshot[1].Id);

        // Update r2 (the second/newer one, which is at position 0).
        log.SetCalledName(r2.Id, "CalledNameForR2", "Axl");

        snapshot = log.Snapshot();
        // Verify length is preserved.
        Assert.Equal(2, snapshot.Length);
        // r2 is at position 0 and was updated
        var updatedR2 = snapshot[0];
        Assert.Equal("CalledNameForR2", updatedR2.CalledName);
        Assert.Equal(r2.Id, updatedR2.Id);
        Assert.Equal("Axl", updatedR2.CalledNameSource);
        // Name should be unchanged (Caller2)
        Assert.Equal("Caller2", updatedR2.Name);
        // Other fields unchanged
        Assert.Equal("3", updatedR2.CallerNumber);
        Assert.Equal("4", updatedR2.CalledNumber);

        // Ensure the updated node (r1) is still present at position 1, unchanged.
        // r1 was at position 1 and should remain there.
        var r1Updated = snapshot[1];
        Assert.Equal(r1.Id, r1Updated.Id);
        Assert.Equal("Caller", r1Updated.Name); // caller name unchanged
        Assert.Equal("1", r1Updated.CallerNumber);
        Assert.Equal("2", r1Updated.CalledNumber);
    }

    [Fact]
    public void SetCalledName_KeepsNewestFirstOrderAfterUpdate()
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

        // Order with AddFirst: third (newest, added last) at head, second, first at tail.
        var before = log.Snapshot();
        Assert.Equal(3, before.Length);
        Assert.Equal(third.Id, before[0].Id);
        Assert.Equal(second.Id, before[1].Id);
        Assert.Equal(first.Id, before[2].Id);

        // Update the newest (third) record.
        log.SetCalledName(third.Id, "CalledForThird", "Axl");

        var after = log.Snapshot();
        Assert.Equal(3, after.Length);
        // third is still newest, at position 0
        Assert.Equal(third.Id, after[0].Id);
        Assert.Equal(second.Id, after[1].Id);
        Assert.Equal(first.Id, after[2].Id);

        var updatedThird = after[0];
        Assert.Equal("CalledForThird", updatedThird.CalledName);
        Assert.Equal("Axl", updatedThird.CalledNameSource);
        Assert.NotNull(updatedThird.CalledName);
        Assert.NotNull(updatedThird.CalledNameSource);
        Assert.Equal(third.Id, after[0].Id);

        // Update the middle (second) record.
        log.SetCalledName(second.Id, "CalledForSecond", "PhoneBook");

        after = log.Snapshot();
        Assert.Equal(3, after.Length);
        Assert.Equal(third.Id, after[0].Id);
        Assert.Equal(second.Id, after[1].Id);
        Assert.Equal(first.Id, after[2].Id);

        // second was updated at position 1
        Assert.NotNull(after[1].CalledName);
        Assert.NotNull(after[1].CalledNameSource);
        Assert.Equal("CalledForSecond", after[1].CalledName);
        Assert.Equal("PhoneBook", after[1].CalledNameSource);
        Assert.Equal(second.Id, after[1].Id);

        // first was NEVER updated - CalledName defaults to null for un-updated records
        // The original test incorrectly asserted Assert.NotNull(after[2].CalledName),
        // but first was never updated so CalledName is naturally null.
        // We only assert NotNull on the updated records (positions 0 and 1).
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
        Assert.Equal(3, snapshot.Length);
        // c is newest (added last), at position 0
        Assert.Equal(c.Id, snapshot[0].Id);
        Assert.Equal(b.Id, snapshot[1].Id);
        Assert.Equal(a.Id, snapshot[2].Id);

        Assert.Equal("CalledC", snapshot[0].CalledName);
        Assert.Equal("Axl", snapshot[0].CalledNameSource);
        Assert.NotNull(snapshot[0].CalledName);
        Assert.NotNull(snapshot[0].CalledNameSource);

        Assert.Equal(c.Id, snapshot[0].Id);
        Assert.Equal(b.Id, snapshot[1].Id);
        Assert.Equal(a.Id, snapshot[2].Id);

        // Update the middle (b) record.
        log.SetCalledName(b.Id, "CalledB", "Uds");

        snapshot = log.Snapshot();
        Assert.Equal(3, snapshot.Length);
        Assert.Equal(c.Id, snapshot[0].Id);
        Assert.Equal(b.Id, snapshot[1].Id);
        Assert.Equal(a.Id, snapshot[2].Id);

        Assert.Equal("CalledB", snapshot[1].CalledName);
        Assert.Equal("Uds", snapshot[1].CalledNameSource);
        Assert.NotNull(snapshot[1].CalledName);
        Assert.NotNull(snapshot[1].CalledNameSource);

        Assert.Equal(c.Id, snapshot[0].Id);
        Assert.Equal(b.Id, snapshot[1].Id);
        Assert.Equal(a.Id, snapshot[2].Id);

        // Update the oldest (a) record.
        log.SetCalledName(a.Id, "CalledA", "PhoneBook");

        snapshot = log.Snapshot();
        Assert.Equal(3, snapshot.Length);
        Assert.Equal(c.Id, snapshot[0].Id);
        Assert.Equal(b.Id, snapshot[1].Id);
        Assert.Equal(a.Id, snapshot[2].Id);

        Assert.Equal("CalledA", snapshot[2].CalledName);
        Assert.Equal("PhoneBook", snapshot[2].CalledNameSource);
        Assert.NotNull(snapshot[2].CalledName);
        Assert.NotNull(snapshot[2].CalledNameSource);

        // Verify no duplicates and that all updated nodes are still present.
        // Count records with each Id - should be exactly 1 each.
        var countA = 0;
        var countB = 0;
        var countC = 0;
        foreach (var rec in snapshot)
        {
            if (rec.Id == a.Id) countA++;
            if (rec.Id == b.Id) countB++;
            if (rec.Id == c.Id) countC++;
        }
        Assert.Equal(1, countA);
        Assert.Equal(1, countB);
        Assert.Equal(1, countC);

        Assert.NotNull(snapshot[0].CalledName);
        Assert.NotNull(snapshot[1].CalledName);
        Assert.NotNull(snapshot[2].CalledName);
        Assert.NotNull(snapshot[0].CalledNameSource);
        Assert.NotNull(snapshot[1].CalledNameSource);
        Assert.NotNull(snapshot[2].CalledNameSource);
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
        Assert.Single(snapshot);
        Assert.Equal("CalledForFirst", snapshot[0].CalledName);
        Assert.Equal("PhoneBook", snapshot[0].CalledNameSource);
    }

    [Fact]
    public void SetCalledName_DoesNothingForMissingRecord()
    {
        var log = new RequestLog();
        log.SetCalledName(999, "Missing", "PhoneBook");

        Assert.Empty(log.Snapshot());
    }
}