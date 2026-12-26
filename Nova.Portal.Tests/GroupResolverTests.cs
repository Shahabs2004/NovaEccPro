namespace Nova.Portal.Tests;

public class GroupResolverTests
{
    [Fact]
    public async Task ResolvesDomainGroupToSid()
    {
        var resolver = new NtAccountGroupResolver();

        var result = await resolver.ResolveAsync(@"BUILTIN\Administrators", CancellationToken.None);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(TestData.LocalAdminsSid, result.Sid);
    }

    [Fact]
    public async Task GroupAtDomainFormIsConverted()
    {
        string? seen = null;
        var resolver = new NtAccountGroupResolver(name =>
        {
            seen = name;
            return TestData.GroupSid;
        });

        var result = await resolver.ResolveAsync("NovaGroup@DOMAIN", CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(@"DOMAIN\NovaGroup", seen);
    }

    [Fact]
    public async Task UnknownNameReturnsFailure()
    {
        var resolver = new NtAccountGroupResolver();

        var result = await resolver.ResolveAsync("NOVA-NO-SUCH-GROUP-9Z", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task ResolverThrowsReturnsFailure()
    {
        var resolver = new NtAccountGroupResolver(_ => throw new InvalidOperationException("no such account"));

        var result = await resolver.ResolveAsync(@"DOMAIN\NovaAdmins", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("DOMAIN\\NovaAdmins", result.Error);
    }

    [Fact]
    public async Task ResolverTimeoutReturnsFailure()
    {
        var resolver = new NtAccountGroupResolver(_ =>
        {
            Thread.Sleep(2000);
            return TestData.GroupSid;
        }, TimeSpan.FromMilliseconds(50));

        var result = await resolver.ResolveAsync(@"DOMAIN\NovaAdmins", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("time", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EmptyNameReturnsFailure()
    {
        var resolver = new NtAccountGroupResolver();

        var result = await resolver.ResolveAsync("   ", CancellationToken.None);

        Assert.False(result.Ok);
    }
}
