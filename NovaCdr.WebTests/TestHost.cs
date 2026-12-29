using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;

namespace NovaCdr.WebTests;

public sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Reversible stand-in for DPAPI, so the tests also run where DPAPI is missing.</summary>
public sealed class FakeProtector : ISecretProtector
{
    public string Protect(string plain) => "enc:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plain));

    public string Unprotect(string text) => text.StartsWith("enc:")
        ? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(text[4..]))
        : throw new FormatException("not protected by this machine");
}

public sealed class FakeCalls : ICallSource
{
    public CallQuery? LastQuery { get; private set; }
    public NumberingSettings? LastNumbering { get; private set; }
    public List<CdrRecord> Rows { get; } = new();
    public Exception? Fail { get; set; }

    /// <summary>Which stored rows a query matches; null means every row, as the older tests expect.</summary>
    public Func<CallQuery, IEnumerable<CdrRecord>>? Match { get; set; }

    /// <summary>Stands in for a count the fake rows cannot produce (for example one above the Excel limit).</summary>
    public int? ForcedTotal { get; set; }

    public int StreamCalls { get; private set; }
    public int CountCalls { get; private set; }
    public int Yielded { get; private set; }

    public RankQuery? LastRankQuery { get; private set; }
    public NumberingSettings? LastRankNumbering { get; private set; }
    public List<RankRow> RankRows { get; } = new();
    public List<LongestRow> LongestRows { get; } = new();

    /// <summary>Holds the stream after <see cref="GateAfter"/> rows until the test releases it.</summary>
    public TaskCompletionSource? Gate { get; set; }
    public int GateAfter { get; set; } = -1;

    private IEnumerable<CdrRecord> Matching(CallQuery query) => Match is null ? Rows : Match(query);

    public Task<CallPage> SearchAsync(CallQuery query, NumberingSettings numbering, CancellationToken ct)
    {
        LastQuery = query;
        LastNumbering = numbering;
        if (Fail is not null) throw Fail;
        var rows = Matching(query).ToList();
        return Task.FromResult(new CallPage(rows.Count, rows));
    }

    public Task<int> CountAsync(CallQuery query, NumberingSettings numbering, CancellationToken ct)
    {
        LastQuery = query;
        LastNumbering = numbering;
        if (Fail is not null) throw Fail;
        CountCalls++;
        return Task.FromResult(ForcedTotal ?? Matching(query).Count());
    }

    public async IAsyncEnumerable<CdrRecord> StreamAsync(CallQuery query, NumberingSettings numbering,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        LastQuery = query;
        LastNumbering = numbering;
        if (Fail is not null) throw Fail;
        StreamCalls++;
        Yielded = 0;
        foreach (var row in Matching(query))
        {
            ct.ThrowIfCancellationRequested();
            if (Gate is not null && Yielded == GateAfter) await Gate.Task;
            Yielded++;
            yield return row;
        }
    }

    public Task<RankPage> RankAsync(RankQuery query, NumberingSettings numbering, CancellationToken ct)
    {
        LastRankQuery = query;
        LastRankNumbering = numbering;
        if (Fail is not null) throw Fail;
        return Task.FromResult(new RankPage(RankRows.ToList()));
    }

    public Task<LongestPage> LongestAsync(RankQuery query, NumberingSettings numbering, CancellationToken ct)
    {
        LastRankQuery = query;
        LastRankNumbering = numbering;
        if (Fail is not null) throw Fail;
        return Task.FromResult(new LongestPage(LongestRows.ToList()));
    }
}

/// <summary>Stands in for CUCM: what the directory query returns, what the test connection says, what was asked.</summary>
public sealed class FakeAxl
{
    public List<NovaCdr.Core.Cucm.AxlDirectoryRow> Rows { get; } = new();
    public Exception? Failure { get; set; }
    public TaskCompletionSource? Hold { get; set; }
    public int QueryCalls { get; private set; }
    public NovaCdr.Core.Cucm.AxlSettings? LastSettings { get; private set; }

    public async Task<IReadOnlyList<NovaCdr.Core.Cucm.AxlDirectoryRow>> QueryAsync(NovaCdr.Core.Cucm.AxlSettings s, CancellationToken ct)
    {
        QueryCalls++;
        LastSettings = s;
        if (Hold is not null) await Hold.Task;
        if (Failure is not null) throw Failure;
        return Rows.ToList();
    }

    public Task<string> TestAsync(NovaCdr.Core.Cucm.AxlSettings s, CancellationToken ct)
    {
        LastSettings = s;
        if (Failure is not null) throw Failure;
        return Task.FromResult("Connected to " + s.Host + ".");
    }
}

public sealed class FakeExtensions : IExtensionSource
{
    public List<Extension> Rows { get; } = new();
    public int GetCalls { get; private set; }
    public IReadOnlyList<string>? ForcedFind { get; set; }

    public Task<IReadOnlyDictionary<string, Extension>> GetAsync(IReadOnlyCollection<string> dns, CancellationToken ct)
    {
        GetCalls++;
        return Task.FromResult<IReadOnlyDictionary<string, Extension>>(
            Rows.Where(r => dns.Contains(r.Dn)).ToDictionary(r => r.Dn));
    }

    public Task<IReadOnlyList<string>> FindDnsAsync(string? name, string? department, int max, CancellationToken ct)
    {
        if (ForcedFind is not null) return Task.FromResult(ForcedFind);
        IReadOnlyList<string> dns = Rows
            .Where(r => (name is null || r.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                        && (department is null || r.Department.Equals(department, StringComparison.OrdinalIgnoreCase)))
            .Select(r => r.Dn).OrderBy(d => d, StringComparer.Ordinal).Take(max).ToList();
        return Task.FromResult(dns);
    }

    public Task<ExtensionPage> ListAsync(ExtensionFilter filter, CancellationToken ct)
    {
        var matching = Rows
            .Where(r => filter.Text is null || r.Dn.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)
                        || r.Name.Contains(filter.Text, StringComparison.OrdinalIgnoreCase))
            .Where(r => filter.Department is null || r.Department.Equals(filter.Department, StringComparison.OrdinalIgnoreCase))
            .Where(r => filter.Kind is null || r.Kind == filter.Kind)
            .OrderBy(r => r.Dn, StringComparer.Ordinal).ToList();
        var size = Math.Clamp(filter.PageSize, 1, ExtensionFilter.MaxPageSize);
        return Task.FromResult(new ExtensionPage(matching.Count,
            matching.Skip((Math.Max(1, filter.Page) - 1) * size).Take(size).ToList()));
    }

    public Task<int> UpsertAsync(IReadOnlyList<Extension> rows, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            Rows.RemoveAll(r => r.Dn == row.Dn);
            Rows.Add(row);
        }

        return Task.FromResult(rows.Count);
    }

    public Task<bool> DeleteAsync(string dn, CancellationToken ct) => Task.FromResult(Rows.RemoveAll(r => r.Dn == dn) > 0);

    public Task<IReadOnlyList<string>> DepartmentsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(Rows.Select(r => r.Department).Where(d => d.Length > 0)
            .Distinct().OrderBy(d => d, StringComparer.Ordinal).ToList());
}

/// <summary>Collects every log line the test host writes, so tests can check what is logged.</summary>
public sealed class ListLogSink : ILoggerProvider
{
    private readonly List<string> _messages;
    private readonly object _gate = new();

    public ListLogSink(List<string> messages) => _messages = messages;

    public ILogger CreateLogger(string categoryName) => new SinkLogger(_messages, _gate);

    public void Dispose() { }

    private sealed class SinkLogger : ILogger
    {
        private readonly List<string> _messages;
        private readonly object _gate;

        public SinkLogger(List<string> messages, object gate)
        {
            _messages = messages;
            _gate = gate;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception);
            lock (_gate) _messages.Add(text);
        }
    }
}

/// <summary>The real web app on a real local port, with storage replaced by <see cref="FakeCalls"/>.</summary>
public sealed class TestHost : IAsyncDisposable
{
    public const string Password = "correct horse battery";

    private sealed class RemoteBox { public IPAddress? Address = IPAddress.Loopback; }

    private readonly WebApplication _app;
    private readonly RemoteBox _remote;
    private readonly List<HttpClient> _clients = new();

    public string Folder { get; }
    public SettingsStore Settings { get; }
    public FakeCalls Calls { get; }
    public FakeExtensions Extensions { get; }
    public FakeAxl Axl { get; }
    public DirectorySync Sync { get; }
    public ManualClock Clock { get; }
    public ImportStatus Import { get; }
    public Uri Address { get; }
    public List<string> Logs { get; }

    /// <summary>The address the server believes the next request came from.</summary>
    public IPAddress? Remote
    {
        get => _remote.Address;
        set => _remote.Address = value;
    }

    private TestHost(WebApplication app, SettingsStore settings, string folder, Uri address,
        FakeCalls calls, FakeExtensions extensions, FakeAxl axl, DirectorySync sync, ManualClock clock, ImportStatus import, RemoteBox remote, List<string> logs)
    {
        _app = app;
        Settings = settings;
        Folder = folder;
        Address = address;
        Calls = calls;
        Extensions = extensions;
        Axl = axl;
        Sync = sync;
        Clock = clock;
        Import = import;
        _remote = remote;
        Logs = logs;
    }

    public static async Task<TestHost> StartAsync(bool setUp = false, Action<AppSettings>? configure = null,
        string? dataFolder = null)
    {
        var folder = dataFolder ?? Path.Combine(Path.GetTempPath(), "novacdr-web-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var settings = new SettingsStore(Path.Combine(folder, "settings.json"), new FakeProtector());
        if (setUp || configure is not null)
            settings.Update(s =>
            {
                if (setUp) s.PasswordHash = PasswordHasher.Hash(Password);
                configure?.Invoke(s);
            });

        var builder = WebApplication.CreateBuilder();
        var logs = new List<string>();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new ListLogSink(logs));
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var calls = new FakeCalls();
        var extensions = new FakeExtensions();
        var axl = new FakeAxl();
        var clock = new ManualClock();
        var sync = new DirectorySync(() => AxlApi.Stored(settings), axl.QueryAsync, extensions.UpsertAsync, clock);
        var import = new ImportStatus();
        var remote = new RemoteBox();
        Api.Configure(builder, new AppServices(settings, calls, extensions, import, clock, sync, axl.TestAsync, _ => remote.Address));

        var app = builder.Build();
        Api.Map(app);
        await app.StartAsync();

        return new TestHost(app, settings, folder, new Uri(app.Urls.First()), calls, extensions, axl, sync, clock, import, remote, logs);
    }

    public HttpClient NewClient()
    {
        var client = new HttpClient(new HttpClientHandler { UseCookies = true }) { BaseAddress = Address };
        _clients.Add(client);
        return client;
    }

    public async Task<HttpClient> SignedInClientAsync()
    {
        var client = NewClient();
        var response = await client.PostAsJsonAsync("/api/login", new { password = Password });
        response.EnsureSuccessStatusCode();
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients) client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        try { Directory.Delete(Folder, recursive: true); } catch (IOException) { /* temp folder */ }
    }

    public static CdrRecord Call(string pkid, string calling = "301", string called = "302", int seconds = 30,
        bool answered = true, int reason = 0, string original = "")
    {
        var start = new DateTime(2026, 12, 5, 8, 0, 0, DateTimeKind.Utc);
        return new CdrRecord("C1", pkid, 1, 7, start, answered ? start : null, start.AddSeconds(seconds), seconds,
            calling, original.Length == 0 ? called : original, called, "", "", "", "PhoneA", "PhoneB", 0, 16, reason, "");
    }
}
