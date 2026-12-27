using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Nova.Portal.Tests;

public sealed class FakeEccServer : IAsyncDisposable
{
    public sealed class RequestRecord
    {
        public string Method = "";
        public string Path = "";
        public string Query = "";
        public string PortalKey = "";
        public List<string> HeaderNames = new();
    }

    private WebApplication? _app;
    public List<RequestRecord> Requests { get; } = new();
    public Func<HttpContext, Task>? Handler { get; set; }
    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    public static async Task<FakeEccServer> StartAsync(Func<HttpContext, Task>? handler = null)
    {
        var server = new FakeEccServer { Handler = handler };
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

            // buffer the response so the client receives a complete body
            var originalBody = ctx.Response.Body;
            using var buffer = new MemoryStream();
            ctx.Response.Body = buffer;
            if (server.Handler is not null) await server.Handler(ctx);
            else { ctx.Response.StatusCode = 200; await ctx.Response.WriteAsync("ok"); }
            ctx.Response.Body = originalBody;
            if (!ctx.Response.Headers.ContainsKey("Content-Length"))
            {
                ctx.Response.ContentLength = buffer.Length;
            }
            buffer.Position = 0;
            await buffer.CopyToAsync(originalBody, ctx.RequestAborted);
            await originalBody.FlushAsync(ctx.RequestAborted);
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