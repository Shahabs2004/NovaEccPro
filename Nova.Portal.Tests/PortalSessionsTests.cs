namespace Nova.Portal.Tests;

public class PortalSessionsTests
{
    private static (PortalSessions Sessions, ManualClock Clock, string Token) Start()
    {
        var clock = new ManualClock();
        var sessions = new PortalSessions(clock);
        var token = sessions.Start(TestData.UserName, new[] { TestData.GroupSid });
        return (sessions, clock, token);
    }

    [Fact]
    public void SessionIsValidBeforeIdleLimit()
    {
        var (sessions, clock, token) = Start();

        clock.Advance(TimeSpan.FromMinutes(29));
        var session = sessions.Touch(token);

        Assert.NotNull(session);
        Assert.Equal(TestData.UserName, session!.UserName);
    }

    [Fact]
    public void SessionExpiresAfterIdleLimit()
    {
        var (sessions, clock, token) = Start();

        clock.Advance(TimeSpan.FromMinutes(31));

        Assert.Null(sessions.Touch(token));
        Assert.Equal(0, sessions.Count);
    }

    [Fact]
    public void SessionExpiresAfterAbsoluteLimitEvenWhenActive()
    {
        var (sessions, clock, token) = Start();

        // Touch every 20 minutes: the idle limit never closes it, the 8 hour limit must.
        for (var i = 0; i < 24; i++)
        {
            clock.Advance(TimeSpan.FromMinutes(20));
            sessions.Touch(token);
        }

        Assert.Null(sessions.Touch(token));
    }

    [Fact]
    public void ActivityExtendsIdleTime()
    {
        var (sessions, clock, token) = Start();

        clock.Advance(TimeSpan.FromMinutes(20));
        Assert.NotNull(sessions.Touch(token));
        clock.Advance(TimeSpan.FromMinutes(20));

        // 40 minutes since sign-in, but only 20 since the last activity.
        Assert.NotNull(sessions.Touch(token));
    }

    [Fact]
    public void EndedSessionIsInvalid()
    {
        var (sessions, _, token) = Start();

        sessions.End(token);

        Assert.Null(sessions.Touch(token));
    }

    [Fact]
    public void UnknownTokenIsInvalid()
    {
        var (sessions, _, _) = Start();

        Assert.Null(sessions.Touch("not-a-token"));
        Assert.Null(sessions.Touch(null));
    }

    [Fact]
    public void TokensAreUniqueAndLong()
    {
        var clock = new ManualClock();
        var sessions = new PortalSessions(clock);

        var first = PortalCookies.NewToken();
        var second = PortalCookies.NewToken();

        Assert.NotEqual(first, second);
        Assert.Equal(64, first.Length);
        Assert.Null(sessions.Touch(first));
    }
}
