namespace NovaIvr.Data.Tests;

public sealed class BlacklistStoreTests : IvrSqlTestBase
{
    [SqlFact]
    public async Task Blacklist_AddThenListAndLookup()
    {
        await Store.AddBlacklistAsync("1000", "test entry", "tester");

        Assert.True(await Store.IsBlacklistedAsync("1000"));
        var entries = await Store.ListBlacklistAsync();
        var entry = Assert.Single(entries);
        Assert.Equal("1000", entry.Number);
        Assert.Equal("test entry", entry.Note);
        Assert.Equal("tester", entry.CreatedBy);
        Assert.True(entry.CreatedUtc > DateTime.UtcNow.AddMinutes(-5));
    }

    [SqlFact]
    public async Task Blacklist_LookupIsExactAfterTrim_EmptyOrNullIsFalse()
    {
        await Store.AddBlacklistAsync("5551");

        Assert.True(await Store.IsBlacklistedAsync(" 5551 "));
        Assert.False(await Store.IsBlacklistedAsync("555"));
        Assert.False(await Store.IsBlacklistedAsync("55510"));
        Assert.False(await Store.IsBlacklistedAsync(null));
        Assert.False(await Store.IsBlacklistedAsync(""));
        Assert.False(await Store.IsBlacklistedAsync("   "));
    }

    [SqlFact]
    public async Task Blacklist_AddDuplicate_IsRefused()
    {
        await Store.AddBlacklistAsync("1000");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.AddBlacklistAsync(" 1000 "));
    }

    [SqlFact]
    public async Task Blacklist_Remove_ReturnsTrueThenFalse()
    {
        await Store.AddBlacklistAsync("5551");

        Assert.True(await Store.RemoveBlacklistAsync(" 5551 "));
        Assert.False(await Store.RemoveBlacklistAsync("5551"));
        Assert.False(await Store.IsBlacklistedAsync("5551"));
    }

    [SqlFact]
    public async Task Blacklist_AddRejectsEmptyAndTooLongNumber()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Store.AddBlacklistAsync(""));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.AddBlacklistAsync("   "));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.AddBlacklistAsync(new string('1', 33)));

        // 32 characters is accepted.
        var max = new string('2', 32);
        await Store.AddBlacklistAsync(max);
        Assert.True(await Store.IsBlacklistedAsync(max));
    }
}
