using System.Data.Common;
using System.Text;
using Microsoft.AspNetCore.Http.Features;
using NovaCdr.Core.Data;

namespace NovaCdr;

public sealed record ExtensionBody(string? Name, string? Department, string? Kind, string? Label, string? Destination);

/// <summary>The extension directory: list, edit, delete, CSV import and export. Every route needs a session.</summary>
public static class ExtensionApi
{
    public const int MaxImportBytes = 5 * 1024 * 1024;

    public static void Map(WebApplication app, IExtensionSource extensions, Func<HttpContext, IResult?> guard, ILogger log)
    {
        // Handlers use block bodies and return the result: an expression body returning a Task would
        // bind to RequestDelegate and the result would never be written.
        // Wraps a handler: session check first, then the storage failures every route shares.
        async Task<IResult> Run(HttpContext ctx, Func<Task<IResult>> action)
        {
            if (guard(ctx) is { } refused) return refused;

            try { return await action(); }
            catch (BadRequestException e) { return Api.Error(400, e.Message); }
            catch (InvalidDataException e) { return Api.Error(400, e.Message); }
            catch (StorageNotConfiguredException e) { return Api.Error(503, e.Message); }
            catch (Exception e) when (e is DbException or TimeoutException)
            {
                log.LogWarning(e, "The extension directory could not be reached");
                return Api.Error(503, "The database is not reachable. Try again in a moment.");
            }
        }

        app.MapGet("/api/extensions", async (HttpContext ctx) => { return await Run(ctx, async () =>
        {
            var q = ctx.Request.Query;
            var kind = q["kind"].ToString().Trim().ToLowerInvariant();
            if (kind.Length > 0 && !ExtensionKinds.IsValid(kind))
                throw new BadRequestException($"kind must be one of: {string.Join(", ", ExtensionKinds.All)}.");

            var filter = new ExtensionFilter(
                Blank(q["text"]), Blank(q["department"]), kind.Length == 0 ? null : kind,
                Number(q["page"], 1, "page", 100_000), Number(q["pageSize"], 100, "pageSize", ExtensionFilter.MaxPageSize));
            var page = await extensions.ListAsync(filter, ctx.RequestAborted);

            return Results.Json(new { total = page.Total, page = filter.Page, pageSize = filter.PageSize, rows = page.Rows.Select(Shape).ToList() });
        }); });

        app.MapPut("/api/extensions/{dn}", async (HttpContext ctx, string dn) => { return await Run(ctx, async () =>
        {
            if (!ctx.Request.HasJsonContentType()) return Api.Error(415, "Send JSON.");

            ExtensionBody? body;
            try { body = await ctx.Request.ReadFromJsonAsync<ExtensionBody>(ctx.RequestAborted); }
            catch (System.Text.Json.JsonException) { body = null; }
            catch (BadHttpRequestException) { body = null; }
            if (body is null) return Api.Error(400, "The request is not valid JSON.");

            var row = new Extension(
                dn.Trim(), (body.Name ?? "").Trim(), (body.Department ?? "").Trim(), ExtensionKinds.Normalize(body.Kind),
                (body.Label ?? "").Trim(), (body.Destination ?? "").Trim(), ExtensionSource.Manual);
            if (ExtensionRules.Problem(row) is string problem) return Api.Error(400, problem);

            await extensions.UpsertAsync(new[] { row }, ctx.RequestAborted);
            return Results.Json(Shape(row));
        }); });

        app.MapDelete("/api/extensions/{dn}", async (HttpContext ctx, string dn) => { return await Run(ctx, async () =>
            await extensions.DeleteAsync(dn.Trim(), ctx.RequestAborted) ? Results.NoContent() : Api.Error(404, "No such number.")); });

        app.MapPost("/api/extensions/import", async (HttpContext ctx) => { return await Run(ctx, async () =>
        {
            if (!(ctx.Request.ContentType ?? "").StartsWith("text/csv", StringComparison.OrdinalIgnoreCase))
                return Api.Error(415, "Send the file as text/csv.");

            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = MaxImportBytes;

            byte[] bytes;
            try
            {
                using var buffer = new MemoryStream();
                await ctx.Request.Body.CopyToAsync(buffer, ctx.RequestAborted);
                bytes = buffer.ToArray();
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Api.Error(413, "The file is larger than 5 MB.");
            }

            // Invalid bytes become U+FFFD, which the parser reports together with its line.
            var text = new UTF8Encoding(false, false).GetString(bytes);
            IReadOnlyList<Extension> rows;
            try { rows = ExtensionCsv.Parse(new StringReader(text), ExtensionSource.Csv); }
            catch (CsvFormatException e) { return Api.Error(400, e.Message); }

            var imported = rows.Count == 0 ? 0 : await extensions.UpsertAsync(rows, ctx.RequestAborted);
            return Results.Json(new { imported });
        }); });

        app.MapGet("/api/extensions.csv", async (HttpContext ctx) => { return await Run(ctx, async () =>
        {
            var rows = new List<Extension>();
            for (var page = 1; ; page++)
            {
                var chunk = await extensions.ListAsync(new ExtensionFilter(null, null, null, page, ExtensionFilter.MaxPageSize), ctx.RequestAborted);
                rows.AddRange(chunk.Rows);
                if (rows.Count >= chunk.Total || chunk.Rows.Count == 0) break;
            }

            var writer = new StringWriter();
            ExtensionCsv.Write(writer, rows);
            // The byte order mark lets Excel read Persian text correctly.
            var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(writer.ToString())).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", "extensions.csv");
        }); });
    }

    private static object Shape(Extension e) => new
    {
        dn = e.Dn, name = e.Name, department = e.Department, kind = e.Kind,
        label = e.Label, destination = e.Destination, source = e.Source.ToString().ToLowerInvariant()
    };

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static int Number(string? text, int fallback, string name, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 1)
            return Math.Min(n, max);

        throw new BadRequestException($"{name} must be a positive number.");
    }
}
