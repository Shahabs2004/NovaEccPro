using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http.Features;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;
using NovaCdr.Core.Excel;
using NovaCdr.Core.Numbering;
using NovaCdr.Core.Time;

namespace NovaCdr;

/// <summary>
/// <c>GET /api/calls/export.xlsx</c>: every call the current filter matches, all pages, as one
/// Excel file. The rows are read and written at the same time, so a large range needs no large
/// memory and the client can cancel halfway.
/// </summary>
public static class CallExport
{
    /// <summary>Excel's hard limit, header row included.</summary>
    public const int MaxRows = 1_048_576;

    public const int MaxDataRows = MaxRows - 1;

    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    // Rows are read in chunks, so the names of a chunk travel in one query and memory stays small.
    private const int Chunk = 500;

    private const int MaxCachedNumbers = 100_000;

    public static void Map(WebApplication app, AppServices services, Func<HttpContext, IResult?> guard, ILogger log)
    {
        app.MapGet("/api/calls/export.xlsx", async (HttpContext ctx) =>
        {
            if (guard(ctx) is { } refused) return refused;

            var settings = services.Settings.Current;
            var clock = Api.ClockFor(settings, out _);

            try
            {
                var selection = await CallSelection.PrepareAsync(
                    ctx.Request.Query, settings.Numbering, clock, services.Extensions, ctx.RequestAborted);

                // The count comes first: a file that is too large for Excel is refused before a byte is written.
                var total = selection.MatchesNothing
                    ? 0
                    : await services.Calls.CountAsync(selection.Query, settings.Numbering, ctx.RequestAborted);
                if (total > MaxDataRows)
                    return Api.Error(400, $"Too many calls for one Excel file ({total}). Narrow the date range or filters.");

                var classifier = new CallClassifier(settings.Numbering);

                // ZipArchive closes the file with one synchronous write; Kestrel refuses those unless the
                // request says so. Only this response is affected.
                ctx.Features.Get<IHttpBodyControlFeature>()!.AllowSynchronousIO = true;
                ctx.Response.ContentType = ContentType;
                ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{FileName(ctx.Request.Query)}\"";

                await XlsxWriter.WriteAsync(ctx.Response.Body, "Calls", CallSheet.Columns,
                    RowsAsync(services.Calls, services.Extensions, selection, settings.Numbering, clock,
                        classifier, ctx.RequestAborted),
                    ctx.RequestAborted);

                return Results.Empty;
            }
            catch (BadRequestException e) { return Api.Error(400, e.Message); }
            catch (StorageNotConfiguredException e) { return Api.Error(503, e.Message); }
            catch (Exception e) when (e is DbException or TimeoutException)
            {
                // Only reachable before the first byte; after that the response is already on its way.
                if (ctx.Response.HasStarted) throw;
                log.LogWarning(e, "The Excel export could not reach the database");
                return Api.Error(503, "The database is not reachable. Try again in a moment.");
            }
        });
    }

    /// <summary><c>calls-20261201-20261231.xlsx</c>: digits of the dates the user searched for.</summary>
    public static string FileName(IQueryCollection query)
    {
        var from = Digits(query["from"].ToString());
        if (from.Length == 0) return "calls.xlsx";

        var to = Digits(query["to"].ToString());
        return $"calls-{from}-{(to.Length == 0 ? from : to)}.xlsx";
    }

    private static string Digits(string text)
    {
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        return digits.Length <= 8 ? digits : digits[..8];
    }

    private static async IAsyncEnumerable<IReadOnlyList<SheetCell>> RowsAsync(ICallSource calls,
        IExtensionSource extensions, CallSelection selection, NumberingSettings numbering, ReportClock clock,
        CallClassifier classifier, [EnumeratorCancellation] CancellationToken ct)
    {
        // A name filter that matched no number matches no call: the file keeps its header only.
        if (selection.MatchesNothing) yield break;

        var names = new Dictionary<string, Extension?>(StringComparer.Ordinal);

        await foreach (var chunk in ChunksAsync(calls.StreamAsync(selection.Query, numbering, ct), ct))
        {
            var unknown = chunk
                .SelectMany(r => new[] { r.Calling, r.OriginalCalled, r.FinalCalled, r.LastRedirect })
                .Where(n => n.Length > 0 && !names.ContainsKey(n))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (unknown.Count > 0)
            {
                if (names.Count > MaxCachedNumbers) names.Clear();
                var found = await extensions.GetAsync(unknown, ct);
                foreach (var number in unknown)
                    names[number] = found.TryGetValue(number, out var extension) ? extension : null;
            }

            Extension? Find(string dn) => names.TryGetValue(dn, out var extension) ? extension : null;

            foreach (var record in chunk)
                yield return CallSheet.Cells(record, clock, classifier,
                    Find(record.Calling), Find(record.OriginalCalled), Find(record.FinalCalled), Find(record.LastRedirect));
        }
    }

    private static async IAsyncEnumerable<IReadOnlyList<CdrRecord>> ChunksAsync(IAsyncEnumerable<CdrRecord> rows,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var chunk = new List<CdrRecord>(Chunk);
        await foreach (var row in rows.WithCancellation(ct))
        {
            chunk.Add(row);
            if (chunk.Count < Chunk) continue;

            yield return chunk;
            chunk = new List<CdrRecord>(Chunk);
        }

        if (chunk.Count > 0) yield return chunk;
    }
}
