using System.Data.Common;
using System.Globalization;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;
using NovaCdr.Core.Time;

namespace NovaCdr;

public static class RankingsApi
{
    public static void Map(WebApplication app, AppServices services, Func<HttpContext, IResult?> guard, ILogger log)
    {
        app.MapGet("/api/reports/rankings", async (HttpContext ctx) =>
        {
            if (guard(ctx) is { } refused) return refused;

            var settings = services.Settings.Current;
            var clock = Api.ClockFor(settings, out _);

            var by = ctx.Request.Query["by"].ToString().Trim();
            var group = ctx.Request.Query["group"].ToString().Trim();
            var metric = ctx.Request.Query["metric"].ToString().Trim();
            var topStr = ctx.Request.Query["top"].ToString().Trim();
            var directionStr = ctx.Request.Query["direction"].ToString().Trim();
            var fromStr = ctx.Request.Query["from"].ToString().Trim();
            var toStr = ctx.Request.Query["to"].ToString().Trim();

            if (string.IsNullOrWhiteSpace(by))
                return Api.Error(400, "The 'by' parameter is required.");
            if (by != "callers" && by != "called" && by != "longest")
                return Api.Error(400, $"Invalid 'by' value: {by}. Must be one of: callers, called, longest.");

            // The longest calls report is neither grouped nor ordered by a metric; those values are ignored.
            var longest = by == "longest";
            if (!longest)
            {
                if (string.IsNullOrWhiteSpace(group)) group = "extension";
                if (group != "extension" && group != "person" && group != "department")
                    return Api.Error(400, $"Invalid 'group' value: {group}. Must be one of: extension, person, department.");

                if (string.IsNullOrWhiteSpace(metric)) metric = "calls";
                if (metric != "calls" && metric != "seconds")
                    return Api.Error(400, $"Invalid metric value: {metric}. Must be one of: calls, seconds.");
            }

            int top = 20;
            if (!string.IsNullOrWhiteSpace(topStr))
            {
                if (!int.TryParse(topStr, NumberStyles.None, CultureInfo.InvariantCulture, out var topVal))
                    return Api.Error(400, "top must be a whole number.");
                if (topVal < 1 || topVal > 100)
                    return Api.Error(400, "top must be between 1 and 100.");
                top = topVal;
            }

            Direction? direction = null;
            if (!string.IsNullOrWhiteSpace(directionStr))
            {
                if (Enum.TryParse<Direction>(directionStr, ignoreCase: true, out var parsed)
                    && Enum.IsDefined(parsed) && !int.TryParse(directionStr, out _))
                {
                    direction = parsed;
                }
                else
                {
                    return Api.Error(400, "direction must be internal, incoming, outgoing or other.");
                }
            }

            if (string.IsNullOrWhiteSpace(fromStr))
                return Api.Error(400, "Enter a start date.");

            (DateTime fromUtc, DateTime toUtcExclusive) range;
            try { range = clock.DayRange(fromStr, toStr.Length == 0 ? fromStr : toStr); }
            catch (FormatException e) { return Api.Error(400, e.Message); }

            try
            {
                if (longest)
                {
                    var longestPage = await services.Calls.LongestAsync(
                        new RankQuery(range.fromUtc, range.toUtcExclusive, by, metric, direction, top),
                        settings.Numbering, ctx.RequestAborted);

                    return Results.Json(new
                    {
                        rows = longestPage.Rows.Select(r => new
                        {
                            time = clock.Format(r.OriginationUtc),
                            calling = r.Calling,
                            callingName = r.CallingName,
                            finalCalled = r.FinalCalled,
                            calledName = r.CalledName,
                            durationSeconds = r.DurationSeconds
                        }).ToList()
                    });
                }

                var page = await services.Calls.RankAsync(
                    new RankQuery(range.fromUtc, range.toUtcExclusive, by, metric, direction, top, group),
                    settings.Numbering, ctx.RequestAborted);

                return Results.Json(new
                {
                    rows = page.Rows.Select(r => new
                    {
                        key = r.Key,
                        name = r.Name,
                        department = r.Department,
                        calls = r.Calls,
                        answeredCalls = r.AnsweredCalls,
                        talkSeconds = r.TalkSeconds
                    }).ToList()
                });
            }
            catch (BadRequestException e) { return Api.Error(400, e.Message); }
            catch (StorageNotConfiguredException e) { return Api.Error(503, e.Message); }
            catch (Exception e) when (e is DbException or TimeoutException)
            {
                log.LogWarning(e, "Rankings could not reach the database");
                return Api.Error(503, "The database is not reachable. Try again in a moment.");
            }
        });
    }
}