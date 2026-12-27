using System.Reflection;

namespace Nova.Portal.Tests;

public class EccShellTests
{
    private static string ReadWwwroot(string name)
    {
        var asm = typeof(PortalApi).Assembly;
        using var stream = asm.GetManifestResourceStream("Nova.Portal.wwwroot." + name);
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void IndexHasEccMenu()
    {
        var html = ReadWwwroot("index.html");
        Assert.Contains("ECC", html);
        Assert.Contains("CDR", html);
        Assert.Contains("IVR", html);
        Assert.Contains("Global Settings", html);
    }

    [Fact]
    public void IndexHasEccIframe()
    {
        var html = ReadWwwroot("index.html");
        Assert.Contains("ecc-ui/", html);
        Assert.Contains("<iframe", html);
    }
}