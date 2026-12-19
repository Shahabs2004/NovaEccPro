using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineBlacklistTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-engine-blacklist-{Guid.NewGuid():N}");

    public EngineBlacklistTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static WorkflowDefinition BranchWorkflow()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "name": "blacklist-branch",
              "startStepId": "check",
              "steps": [
                { "id": "check", "type": "CheckBlacklist", "settings": {}, "next": { "allowed": "allowed", "blocked": "blocked" } },
                { "id": "blocked", "type": "SetVariable", "settings": { "name": "Branch", "value": "blocked", "type": "text" }, "next": { "success": "save" } },
                { "id": "allowed", "type": "SetVariable", "settings": { "name": "Branch", "value": "allowed", "type": "text" }, "next": { "success": "save" } },
                { "id": "save", "type": "SaveCallData", "settings": { "variables": [ "Branch", "IsBlacklisted" ] }, "next": { "success": "end" } },
                { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
              ]
            }
            """;
        return WorkflowParser.Parse(json);
    }

    private static SipLog FileLog(string directory)
        => new(directory, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });

    private static string SingleLogText(string directory)
    {
        var file = Directory.EnumerateFiles(directory, "nova-ivr-engine-*.log").OrderBy(name => name).Last();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task Blacklist_1_Db_BlockedCaller_TakesBlockedBranch()
    {
        var store = new FakeCallStore();
        store.Blacklist.Add("5551");
        var context = new FakeCallContext { CallerId = "5551", CalledNumber = "1000" };
        var handler = new EngineCallHandler(
            BranchWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(4, 2));

        await handler.HandleAsync(context, CancellationToken.None);

        Assert.Equal(1, store.BlacklistCalls);
        Assert.NotNull(store.CompletedCall);
        Assert.Equal("blocked", store.CompletedCall!.Variables.Single(v => v.Name == "Branch").Value);
        Assert.Equal("true", store.CompletedCall.Variables.Single(v => v.Name == "IsBlacklisted").Value);
        Assert.Contains(store.CompletedCall.Events, e => e.StepId == "check" && e.Outcome == "blocked");
    }

    [Fact]
    public async Task Blacklist_2_Db_AllowedCaller_TakesAllowedBranch()
    {
        var store = new FakeCallStore();
        store.Blacklist.Add("5551");
        var context = new FakeCallContext { CallerId = "1000", CalledNumber = "888" };
        var handler = new EngineCallHandler(
            BranchWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(4, 2));

        await handler.HandleAsync(context, CancellationToken.None);

        Assert.Equal(1, store.BlacklistCalls);
        Assert.NotNull(store.CompletedCall);
        Assert.Equal("allowed", store.CompletedCall!.Variables.Single(v => v.Name == "Branch").Value);
        Assert.Equal("false", store.CompletedCall.Variables.Single(v => v.Name == "IsBlacklisted").Value);
        Assert.Contains(store.CompletedCall.Events, e => e.StepId == "check" && e.Outcome == "allowed");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blacklist_3_NullOrEmptyNumber_IsAllowed(string? callerId)
    {
        var store = new FakeCallStore();
        store.Blacklist.Add("5551");
        var context = new FakeCallContext { CallerId = callerId, CalledNumber = "1000" };
        var handler = new EngineCallHandler(
            BranchWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(4, 2));

        await handler.HandleAsync(context, CancellationToken.None);

        Assert.Equal(1, store.BlacklistCalls);
        Assert.NotNull(store.CompletedCall);
        Assert.Equal("allowed", store.CompletedCall!.Variables.Single(v => v.Name == "Branch").Value);
        Assert.Equal("false", store.CompletedCall.Variables.Single(v => v.Name == "IsBlacklisted").Value);
    }

    [Fact]
    public async Task Blacklist_4_StoreError_FailsClosed_LogsOneLineWithoutNumbers()
    {
        var logDirectory = Path.Combine(_root, "logs");
        Directory.CreateDirectory(logDirectory);
        var store = new FakeCallStore
        {
            BlacklistFailure = new IvrStoreException(
                "The IVR database on server 'srv1', database 'NovaIvr' could not be reached or a command failed. SQL error 4060: test failure"),
        };
        using var log = FileLog(logDirectory);
        var context = new FakeCallContext { CallerId = "5551", CalledNumber = "1000", Log = log };
        var handler = new EngineCallHandler(
            BranchWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(4, 2));

        await handler.HandleAsync(context, CancellationToken.None);
        log.Dispose();

        var text = SingleLogText(logDirectory);
        var errorLines = text.Split('\n').Where(line => line.Contains(" ERROR ", StringComparison.Ordinal)).ToList();
        Assert.Single(errorLines);
        Assert.Contains("SQL error 4060", errorLines[0]);
        Assert.Contains("srv1", errorLines[0]);
        Assert.Contains("NovaIvr", errorLines[0]);
        Assert.DoesNotContain("5551", errorLines[0]);
        Assert.DoesNotContain("1000", errorLines[0]);

        Assert.NotNull(store.CompletedCall);
        Assert.Equal(CallStatus.Failed, store.CompletedCall!.Status);
        Assert.DoesNotContain(store.CompletedCall.Variables, v => v.Name == "Branch");
        Assert.DoesNotContain(store.CompletedCall.Events, e => e.StepId == "check");
    }

    [Fact]
    public async Task Blacklist_5_FileMode_IsBlacklistedStillThrowsSameMessage()
    {
        var context = new FakeCallContext();
        var channel = new EngineCallChannel(context, new EngineCallSettings());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => channel.IsBlacklistedAsync("1000", CancellationToken.None));

        Assert.Equal(
            "The engine has no database connection. The CheckBlacklist step is not available.",
            error.Message);
    }
}
