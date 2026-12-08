using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;

namespace NovaCdr.WebTests;

public class CallExportTests
{
    private const string Url = "/api/calls/export.xlsx?from=2026/12/05";

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    /// <summary>The sheet's rows as cell text, header included.</summary>
    private static async Task<List<List<string>>> SheetAsync(byte[] file)
    {
        using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open(), Encoding.UTF8);
        var document = XDocument.Parse(await reader.ReadToEndAsync());
        var ns = document.Root!.Name.Namespace;

        return document.Descendants(ns + "row").Select(row => row.Elements(ns + "c")
            .Select(c => (string?)c.Attribute("t") == "inlineStr"
                ? (string?)c.Element(ns + "is")?.Element(ns + "t") ?? ""
                : (string?)c.Element(ns + "v") ?? "")
            .ToList()).ToList();
    }

    /// <summary>Names for two numbers and eight calls whose filters can be answered by the fake.</summary>
    private static void Fill(TestHost host)
    {
        host.Extensions.Rows.Add(new Extension("301", "Test Person", "Sales", "person", "", "", ExtensionSource.Manual));
        host.Extensions.Rows.Add(new Extension("302", "Other Person", "Support", "person", "", "", ExtensionSource.Manual));

        host.Calls.Rows.AddRange(new[]
        {
            TestHost.Call("a", calling: "301", called: "302", seconds: 30),
            TestHost.Call("b", calling: "301", called: "09120000000", seconds: 60),
            TestHost.Call("c", calling: "09120000000", called: "301", seconds: 0, answered: false),
            TestHost.Call("d", calling: "301", called: "302", seconds: 10, answered: false),
            TestHost.Call("e", calling: "303", called: "304", seconds: 5)
        });

        var classifier = new CallClassifier(new NumberingSettings());
        host.Calls.Match = query => host.Calls.Rows.Where(r =>
            (query.Numbers.Count == 0
             || new[] { r.Calling, r.OriginalCalled, r.FinalCalled, r.LastRedirect }
                 .Any(n => n.Length > 0 && query.Numbers.Contains(n)))
            && (query.Direction is null || classifier.GetDirection(r.Calling, r.FinalCalled) == query.Direction)
            && (query.Answered is null || (r.ConnectUtc is not null) == query.Answered));
    }

    [Fact]
    public async Task ExportWithoutSession_401()
    {
        await using var host = await TestHost.StartAsync(setUp: true);

        var response = await host.NewClient().GetAsync(Url);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, host.Calls.StreamCalls);
    }

    [Theory]
    [InlineData("from=hello")]
    [InlineData("")]
    [InlineData("from=2026/12/05&direction=sideways")]
    public async Task ExportWithBadInput_400(string query)
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls/export.xlsx?" + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await Json(response)).GetProperty("error").GetString()));
        Assert.Equal(0, host.Calls.StreamCalls);
    }

    [Theory]
    [InlineData("from=2026/12/05")]
    [InlineData("from=2026/12/05&name=Test")]
    [InlineData("from=2026/12/05&department=Sales")]
    [InlineData("from=2026/12/05&direction=Outgoing&answered=true")]
    [InlineData("from=2026/12/05&page=5&pageSize=50")]
    public async Task ExportHoldsExactlyTheRowsTheListCounts(string query)
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        Fill(host);
        var client = await host.SignedInClientAsync();

        var list = await Json(await client.GetAsync("/api/calls?" + query));
        var total = list.GetProperty("total").GetInt32();
        var numbers = host.Calls.LastQuery!.Numbers.ToArray();

        var response = await client.GetAsync("/api/calls/export.xlsx?" + query);
        response.EnsureSuccessStatusCode();
        var sheet = await SheetAsync(await response.Content.ReadAsByteArrayAsync());

        Assert.Equal(1, host.Calls.StreamCalls);
        Assert.Equal(numbers, host.Calls.LastQuery!.Numbers.ToArray());
        Assert.Equal(total, sheet.Count - 1);
        Assert.Equal("Time", sheet[0][0]);
        Assert.Equal("Duration (s)", sheet[0][13]);
    }

    [Fact]
    public async Task NameFilterNarrowsBothTheListAndTheFile()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        Fill(host);
        var client = await host.SignedInClientAsync();

        var list = await Json(await client.GetAsync("/api/calls?from=2026/12/05&name=Test+Person"));
        var sheet = await SheetAsync(await (await client.GetAsync(
            "/api/calls/export.xlsx?from=2026/12/05&name=Test+Person")).Content.ReadAsByteArrayAsync());

        Assert.Equal(4, list.GetProperty("total").GetInt32());
        Assert.Equal(new[] { "301" }, host.Calls.LastQuery!.Numbers.ToArray());
        Assert.Equal(4, sheet.Count - 1);
    }

    [Fact]
    public async Task EmptyResult_IsAValidFileWithOnlyTheHeader()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        Fill(host);
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls/export.xlsx?from=2026/12/05&name=No+Such+Person");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            response.Content.Headers.ContentType!.MediaType);
        var sheet = await SheetAsync(await response.Content.ReadAsByteArrayAsync());
        Assert.Single(sheet);
        Assert.Equal("Time", sheet[0][0]);
    }

    [Fact]
    public async Task TooManyRows_400WithoutAnExcelFile()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        Fill(host);
        host.Calls.ForcedTotal = 1_048_576;
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync(Url);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Too many calls for one Excel file (1048576)", (await Json(response)).GetProperty("error").GetString());
        Assert.StartsWith("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.DoesNotContain("PK", body[..Math.Min(2, body.Length)]);
        Assert.Equal(0, host.Calls.StreamCalls);
    }

    [Fact]
    public async Task FileNameAndContentTypeAreTheExcelOnes()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        Fill(host);
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls/export.xlsx?from=2026/12/01&to=2026/12/31");

        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("calls-20261201-20261231.xlsx",
            response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
    }

    [Fact]
    public async Task FileIsWrittenWhileTheRowsAreRead()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Rows.AddRange(Enumerable.Range(0, 5000).Select(i => TestHost.Call("p" + i)));
        var gate = new TaskCompletionSource();
        host.Calls.Gate = gate;
        host.Calls.GateAfter = 2500;
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync();

        // The first bytes exist before the last row has been read: the file is not built in memory first.
        var head = new byte[1];
        await stream.ReadAsync(head).AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (host.Calls.Yielded < 2500 && DateTime.UtcNow < deadline) await Task.Delay(20);

        Assert.Equal(2500, host.Calls.Yielded);
        Assert.False(gate.Task.IsCompleted);
        Assert.Equal(1, host.Calls.StreamCalls);
        Assert.Equal(1, host.Calls.CountCalls);

        gate.SetResult();
        using var buffer = new MemoryStream();
        await buffer.WriteAsync(head);
        await stream.CopyToAsync(buffer);
        var sheet = await SheetAsync(buffer.ToArray());

        Assert.Equal(5001, sheet.Count);
        Assert.Equal(5000, host.Calls.Yielded);
    }

    [Fact]
    public async Task DatabaseDown_503NotAnEmptyFile()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Fail = new TimeoutException("secret server name");
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync(Url);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("secret server name", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task NamesComeFromTheDirectoryInTheFile()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        Fill(host);
        var client = await host.SignedInClientAsync();

        var sheet = await SheetAsync(await (await client.GetAsync(Url)).Content.ReadAsByteArrayAsync());
        var row = sheet.Skip(1).First(r => r[1] == "301");

        Assert.Equal("Test Person", row[2]);
        Assert.Equal("Sales", row[3]);
        Assert.Equal("30", row[13]);
        Assert.Equal("Yes", row[15]);
    }
}
