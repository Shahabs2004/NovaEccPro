using NovaCdr.Core.Data;

namespace NovaCdr.Tests;

public class PersianTextTests
{
    [Fact]
    public void ArabicYehAndKafBecomePersian()
    {
        Assert.Equal("\u06A9\u0631\u06CC\u0645\u06CC", PersianText.Normalize("\u0643\u0631\u064A\u0645\u064A"));
        Assert.Equal("\u06CC", PersianText.Normalize("\u0649"));
    }

    [Fact]
    public void PersianAndLatinTextIsUnchanged()
    {
        Assert.Equal("\u06A9\u0627\u0631\u0628\u0631 Test 301", PersianText.Normalize("\u06A9\u0627\u0631\u0628\u0631 Test 301"));
        Assert.Equal("", PersianText.Normalize(""));
        Assert.Equal("", PersianText.Normalize(null));
    }
}
