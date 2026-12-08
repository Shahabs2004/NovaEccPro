using NovaCdr.Core.Data;

namespace NovaCdr.Tests;

public class ExtensionCsvTests
{
    private const ExtensionSource Csv = ExtensionSource.Csv;

    private static IReadOnlyList<Extension> Parse(string text, ExtensionSource source = Csv) =>
        ExtensionCsv.Parse(new StringReader(text), source);

    private static CsvFormatException Fails(string text) =>
        Assert.Throws<CsvFormatException>(() => Parse(text));

    private static string Export(params Extension[] rows)
    {
        var writer = new StringWriter();
        ExtensionCsv.Write(writer, rows);
        return writer.ToString();
    }

    [Fact]
    public void ParsesBasicFile()
    {
        var rows = Parse("dn,name,department,kind,label,destination\r\n301,Test Person,Sales,person,,\r\n" +
                         "302,,,shortcut,Front desk,09120000000\r\n");

        Assert.Equal(2, rows.Count);
        Assert.Equal(new Extension("301", "Test Person", "Sales", "person", "", "", Csv), rows[0]);
        Assert.Equal(new Extension("302", "", "", "shortcut", "Front desk", "09120000000", Csv), rows[1]);
    }

    [Fact]
    public void SourceIsWhateverTheCallerSays() =>
        Assert.Equal(ExtensionSource.Manual, Parse("dn\n301", ExtensionSource.Manual)[0].Source);

    [Fact]
    public void ColumnOrderAndHeaderCaseDoNotMatter()
    {
        var rows = Parse("Name, DN ,KIND,unknown column\n\"Test Person\",301,Person,whatever\n");

        Assert.Equal("301", rows[0].Dn);
        Assert.Equal("Test Person", rows[0].Name);
        Assert.Equal("person", rows[0].Kind);
    }

    [Fact]
    public void OnlyDnIsRequired()
    {
        var row = Parse("dn\n301\n")[0];

        Assert.Equal(new Extension("301", "", "", "other", "", "", Csv), row);
    }

    [Fact]
    public void SkipsBlankLines()
    {
        var rows = Parse("\n\ndn,name\n\n301,A\n   \n\r\n302,B\n\n");

        Assert.Equal(new[] { "301", "302" }, rows.Select(r => r.Dn).ToArray());
    }

    [Fact]
    public void BomIsIgnored() =>
        Assert.Equal("301", Parse("﻿dn,name\r\n301,A")[0].Dn);

    [Fact]
    public void LastRowNeedsNoNewline() =>
        Assert.Equal(2, Parse("dn\n301\n302").Count);

    [Fact]
    public void PersianAndArabicDigitsBecomeLatin()
    {
        var row = Parse("dn,destination\n۴۰۰,٠٩١٢\n")[0];

        Assert.Equal("400", row.Dn);
        Assert.Equal("0912", row.Destination);
    }

    [Fact]
    public void PersianTextIsKept() =>
        Assert.Equal("کاربر آزمایشی", Parse("dn,name\n301,کاربر آزمایشی")[0].Name);

    [Fact]
    public void ValuesAreTrimmed()
    {
        var row = Parse("dn,name,kind\n  301 ,  Test Person ,  PERSON ")[0];

        Assert.Equal(("301", "Test Person", "person"), (row.Dn, row.Name, row.Kind));
    }

    [Fact]
    public void BlankKindMeansOther() =>
        Assert.Equal("other", Parse("dn,kind\n301,")[0].Kind);

    [Fact]
    public void MissingDnColumnFailsOnTheHeaderLine()
    {
        Assert.Equal(1, Fails("name,department\nA,B").Line);
        Assert.Equal(3, Fails("\n\nname\nA").Line);
    }

    [Fact]
    public void EmptyFileFails()
    {
        Fails("");
        Fails("\n  \n");
    }

    [Fact]
    public void EmptyDnFailsWithItsLine() =>
        Assert.Equal(3, Fails("dn,name\n301,A\n,B\n").Line);

    [Fact]
    public void UnknownKindFailsWithItsLine()
    {
        var error = Fails("dn,kind\n301,person\n302,robot");

        Assert.Equal(3, error.Line);
        Assert.Contains("robot", error.Message);
    }

    [Fact]
    public void DuplicateDnFailsNamingBothLines()
    {
        var error = Fails("dn\n301\n302\n301");

        Assert.Equal(4, error.Line);
        Assert.Contains("line 2", error.Message);
    }

    [Fact]
    public void DuplicateAcrossDigitStylesIsStillADuplicate() =>
        Assert.Equal(3, Fails("dn\n301\n۳۰۱").Line);

    [Fact]
    public void TooLongValueFails() =>
        Assert.Equal(2, Fails("dn,name\n301," + new string('x', 201)).Line);

    [Fact]
    public void TooManyValuesFailsButTrailingEmptyOnesDoNot()
    {
        Assert.Equal(2, Fails("dn,name\n301,A,extra").Line);
        Assert.Equal("301", Parse("dn,name\n301,A,,")[0].Dn);
    }

    [Fact]
    public void ShortRowsAreFilledWithBlanks() =>
        Assert.Equal("", Parse("dn,name,department\n301")[0].Department);

    [Fact]
    public void UnclosedQuoteFailsWithItsStartLine() =>
        Assert.Equal(3, Fails("dn,name\n301,A\n302,\"never closed\n303,B").Line);

    [Fact]
    public void LineNumbersCountNewlinesInsideQuotes() =>
        Assert.Equal(6, Fails("dn,name\n301,\"two\nlines\nhere\"\n302,A\n,B").Line);

    [Fact]
    public void NothingIsReturnedWhenAnyLineIsBad() =>
        Assert.Throws<CsvFormatException>(() => Parse("dn,kind\n301,person\n302,person\n303,robot"));

    [Fact]
    public void QuotedCommasQuotesAndNewlinesRoundTrip()
    {
        var rows = new[]
        {
            new Extension("301", "Person, Test", "Sales \"North\"", "person", "line one\r\nline two", "", Csv),
            new Extension("302", " padded ", "", "shortcut", "", "09120000000", Csv)
        };

        var back = Parse(Export(rows));

        Assert.Equal(new[] { "Person, Test", "padded" }, back.Select(r => r.Name).ToArray());
        Assert.Equal("Sales \"North\"", back[0].Department);
        Assert.Equal("line one\r\nline two", back[0].Label);
    }

    [Fact]
    public void ExportHasHeaderAndWindowsLineEndings() =>
        Assert.Equal("dn,name,department,kind,label,destination\r\n301,A,,person,,\r\n",
            Export(new Extension("301", "A", "", "person", "", "", Csv)));

    [Theory]
    [InlineData("=SUM(A1)")]
    [InlineData("+49 123")]
    [InlineData("-1")]
    [InlineData("@cmd")]
    public void ExportNeutralisesFormulas(string name)
    {
        var text = Export(new Extension("301", name, "", "person", "", "", Csv));

        Assert.Contains(",'" + name + ",", text);
        Assert.Equal(name, Parse(text)[0].Name);
    }

    [Fact]
    public void NormalNamesAreNotTouchedAndAnApostropheSurvives()
    {
        var text = Export(new Extension("301", "O'Brien", "", "person", "", "", Csv),
            new Extension("302", "'=odd", "", "person", "", "", Csv));

        Assert.Contains(",O'Brien,", text);
        var back = Parse(text);
        Assert.Equal("O'Brien", back[0].Name);
        Assert.Equal("'=odd", back[1].Name);
    }

    [Fact]
    public void PlusSignedDestinationRoundTrips()
    {
        var back = Parse(Export(new Extension("302", "", "", "mobile", "", "+989120000000", Csv)));

        Assert.Equal("+989120000000", back[0].Destination);
    }

    [Fact]
    public void ImportOfAnExcelStyleFileWorks()
    {
        // Excel with a Persian locale saves UTF-8 with a BOM, CRLF line ends and a trailing blank row.
        var rows = Parse("﻿dn,name,department\r\n۳۰۱,کاربر,فروش\r\n302,User,\r\n\r\n");

        Assert.Equal(new[] { "301", "302" }, rows.Select(r => r.Dn).ToArray());
        Assert.Equal("فروش", rows[0].Department);
    }

    [Fact]
    public void MisEncodedFileIsRejectedWithItsLine()
    {
        // A Windows-1256 file read as UTF-8 turns every Persian letter into U+FFFD.
        var error = Fails("dn,name\n301,Good\n302,\uFFFD\uFFFD\uFFFD");

        Assert.Equal(3, error.Line);
        Assert.Contains("UTF-8", error.Message);
    }
}
