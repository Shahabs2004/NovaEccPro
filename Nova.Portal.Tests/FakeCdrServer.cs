using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Nova.Portal.Tests;

/// <summary>A stand-in for NOVA CDR. It records every request and never buffers the response.</summary>
public sealed class FakeCdrServer : IAsyncDisposable
{
    public sealed class RequestRecord
    {
        public string Method = "";
        public string Path = "";
        public string Query = "";
        public string PortalKey = "";
        public long BodyLength;
        public List<string> HeaderNames = new();
    }

    private WebApplication? _app;
    public List<RequestRecord> Requests { get; } = new();
    public Func<HttpContext, Task>? Handler { get; set; }
    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    public static async Task<FakeCdrServer> StartAsync(Func<HttpContext, Task>? handler = null)
    {
        var server = new FakeCdrServer { Handler = handler };
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.Map("/{**path}", async ctx =>
        {
            var rec = new RequestRecord
            {
                Method = ctx.Request.Method,
                Path = ctx.Request.Path.Value ?? "",
                Query = ctx.Request.QueryString.Value ?? "",
                PortalKey = ctx.Request.Headers["X-Nova-Portal-Key"].ToString(),
                HeaderNames = ctx.Request.Headers.Keys.ToList()
            };
            server.Requests.Add(rec);

            try
            {
                using var sink = new MemoryStream();
                await ctx.Request.Body.CopyToAsync(sink, ctx.RequestAborted);
                rec.BodyLength = sink.Length;
            }
            catch (Exception)
            {
                // The portal cut the body off (size limit). Nothing to read.
            }

            if (server.Handler is not null) await server.Handler(ctx);
            else { ctx.Response.StatusCode = 200; await ctx.Response.WriteAsync("ok"); }
        });
        await app.StartAsync();
        server._app = app;
        server.Address = new Uri(app.Urls.First());
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) { await _app.StopAsync(); await _app.DisposeAsync(); }
    }
}
