using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class PortalCookieTests
{
    [Fact]
    public void CookieIsHttpOnly()
    {
        Assert.True(PortalCookies.Options(isHttps: true).HttpOnly);
    }

    [Fact]
    public void CookieIsSameSiteStrict()
    {
        Assert.Equal(SameSiteMode.Strict, PortalCookies.Options(isHttps: true).SameSite);
    }

    [Fact]
    public void CookieIsSecureOnHttps()
    {
        Assert.True(PortalCookies.Options(isHttps: true).Secure);
    }

    [Fact]
    public void CookieIsNotSecureOnLoopbackHttp()
    {
        Assert.False(PortalCookies.Options(isHttps: false).Secure);
    }

    [Fact]
    public void CookiePathIsRoot()
    {
        Assert.Equal("/", PortalCookies.Options(isHttps: true).Path);
    }

    [Fact]
    public void CookieLifetimeIsTheSessionLimit()
    {
        Assert.Equal(PortalLimits.SessionAbsolute, PortalCookies.Options(isHttps: true).MaxAge);
    }

    [Fact]
    public void TokenIsLongEnoughAndUnique()
    {
        var first = PortalCookies.NewToken();
        var second = PortalCookies.NewToken();

        Assert.NotEqual(first, second);
        Assert.Equal(64, first.Length);
        Assert.Equal(64, second.Length);
    }
}
