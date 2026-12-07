using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NovaCdr.Core.Data;

namespace NovaCdr.WebTests;

public class ExtensionApiTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static StringContent Csv(string text) => new(text, new UTF8Encoding(false), "text/csv");

    private static Extension Ext(string dn, string name, string kind = "person") =>
        new(dn, name, "", kind, "", "", ExtensionSource.Manual);

    [Fact]
    public async Task EveryEndpointNeedsASession_401()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = host.NewClient();
        var body = JsonContent.Create(new { name = "x" });

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/extensions")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsync("/api/extensions/301", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync("/api/extensions/301")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/extensions/import", Csv("dn\n1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/extensions.csv")).StatusCode);
    }

    [Fact]
    public async Task PutWithUnknownKindIs400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PutAsJsonAsync("/api/extensions/301", new { name = "A", kind = "robot" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("robot", (await Json(response)).GetProperty("error").GetString());
        Assert.Empty(host.Extensions.Rows);
    }

    [Fact]
    public async Task PutWithTooLongNumberIs400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PutAsJsonAsync("/api/extensions/" + new string('9', 65), new { name = "A" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task PutNeedsJson_415()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PutAsync("/api/extensions/301", new StringContent("{}", Encoding.UTF8, "text/plain"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task PutStoresAsManual()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PutAsJsonAsync("/api/extensions/301",
            new { name = " Test Person ", department = "Sales", kind = "Person", label = "", destination = "" });

        response.EnsureSuccessStatusCode();
        var stored = Assert.Single(host.Extensions.Rows);
        Assert.Equal(("301", "Test Person", "Sales", "person", ExtensionSource.Manual),
            (stored.Dn, stored.Name, stored.Department, stored.Kind, stored.Source));
    }

    [Fact]
    public async Task ListFiltersAndPages()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.Rows.AddRange(new[] { Ext("301", "Ali"), Ext("302", "Sara"), Ext("8400", "Mobile", "shortcut") });
        var client = await host.SignedInClientAsync();

        var all = await Json(await client.GetAsync("/api/extensions?pageSize=2"));
        var shortcuts = await Json(await client.GetAsync("/api/extensions?kind=shortcut"));
        var bad = await client.GetAsync("/api/extensions?kind=robot");

        Assert.Equal(3, all.GetProperty("total").GetInt32());
        Assert.Equal(2, all.GetProperty("rows").GetArrayLength());
        Assert.Equal("8400", shortcuts.GetProperty("rows")[0].GetProperty("dn").GetString());
        Assert.Equal("manual", shortcuts.GetProperty("rows")[0].GetProperty("source").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task DeleteRemovesAndMissingIs404()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.Rows.Add(Ext("301", "Ali"));
        var client = await host.SignedInClientAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/extensions/301")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/extensions/301")).StatusCode);
        Assert.Empty(host.Extensions.Rows);
    }

    [Fact]
    public async Task ImportAppliesGoodFileAsCsv()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsync("/api/extensions/import",
            Csv("dn,name,department,kind\r\n301,علی کریمی,Sales,person\r\n8400,Mobile,,shortcut\r\n"));

        response.EnsureSuccessStatusCode();
        Assert.Equal(2, (await Json(response)).GetProperty("imported").GetInt32());
        Assert.Equal(2, host.Extensions.Rows.Count);
        Assert.Equal("علی کریمی", host.Extensions.Rows.Single(r => r.Dn == "301").Name);
        Assert.True(host.Extensions.Rows.All(r => r.Source == ExtensionSource.Csv));
    }

    [Fact]
    public async Task ImportRejectsBadFileWith400AndLineNumber()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsync("/api/extensions/import", Csv("dn,name\r\n301,Ali\r\n,NoNumber\r\n"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Line 3", (await Json(response)).GetProperty("error").GetString());
        Assert.Empty(host.Extensions.Rows);
    }

    [Fact]
    public async Task ImportRejectsFileThatIsNotUtf8()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        var bytes = new byte[] { (byte)'d', (byte)'n', (byte)',', (byte)'n', (byte)'a', (byte)'m', (byte)'e', 13, 10,
            (byte)'1', (byte)',', 0xE4, 0xF6 };
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("text/csv");

        var response = await client.PostAsync("/api/extensions/import", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("UTF-8", (await Json(response)).GetProperty("error").GetString());
        Assert.Empty(host.Extensions.Rows);
    }

    [Fact]
    public async Task ImportWithWrongContentTypeIs415()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsync("/api/extensions/import", new StringContent("dn\n1", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task ImportAbove5MbIs413()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        var big = "dn,name\r\n" + string.Concat(Enumerable.Repeat("1,aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\r\n", 140_000));

        // Kestrel may close the connection while the client is still sending; that also counts as refused.
        try
        {
            var response = await client.PostAsync("/api/extensions/import", Csv(big));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
        catch (HttpRequestException) { /* connection cut by the server */ }

        Assert.Empty(host.Extensions.Rows);
    }

    [Fact]
    public async Task OrdinaryPostsStillLimitedTo64Kb()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = host.NewClient();

        var response = await client.PostAsync("/api/login", new StringContent(
            "{\"password\":\"" + new string('x', 100_000) + "\"}", Encoding.UTF8, "application/json"));

        Assert.False(response.IsSuccessStatusCode);
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ExportDownloadsCsvWithAttachmentHeader()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.Rows.Add(Ext("301", "علی"));
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/extensions.csv");
        var bytes = await response.Content.ReadAsByteArrayAsync();

        response.EnsureSuccessStatusCode();
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        var text = new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        Assert.StartsWith("dn,name,department,kind,label,destination", text);
        Assert.Contains("301,علی", text);
    }

    [Fact]
    public async Task ExportNeutralisesFormulas()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.Rows.Add(Ext("301", "=HYPERLINK(\"x\")"));
        var client = await host.SignedInClientAsync();

        var text = await (await client.GetAsync("/api/extensions.csv")).Content.ReadAsStringAsync();

        Assert.Contains("'=HYPERLINK", text);
    }

    [Fact]
    public async Task ExportCoversMoreThanOnePage()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        for (var i = 0; i < 1203; i++) host.Extensions.Rows.Add(Ext("n" + i.ToString("D5"), "P" + i));
        var client = await host.SignedInClientAsync();

        var text = await (await client.GetAsync("/api/extensions.csv")).Content.ReadAsStringAsync();

        Assert.Equal(1204, text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }
}
