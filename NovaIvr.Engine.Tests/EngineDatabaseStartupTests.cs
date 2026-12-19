using NovaIvr.Data;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineDatabaseStartupTests
{
    private static EngineConfiguration DbConfig(string name = "main") => new EngineConfiguration
    {
        Sip = new NovaIvr.Telephony.SipTestSettings { AudioFolder = Path.GetTempPath() },
        WorkflowSource = "Database",
        WorkflowName = name,
    };

    private static PublishedWorkflow MakePublished(string json) => new(
        1, 1, 1, json, DateTime.UtcNow, null, null);

    [Fact]
    public async Task Db_MissingName_IsRefused()
    {
        var store = new FakeWorkflowStore();
        var result = await EngineStartup.CheckAsync(DbConfig(""), store);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("workflowName is required", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Db_Unreachable_IsRefused()
    {
        var store = new FakeWorkflowStore { ThrowOnAccess = new InvalidOperationException("boom") };
        var result = await EngineStartup.CheckAsync(DbConfig("main"), store);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("not reachable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Db_OldSchema_IsRefused()
    {
        var store = new FakeWorkflowStore { SchemaOk = false, Exists = true, Published = MakePublished("{\"schemaVersion\":1,\"name\":\"x\",\"startStepId\":\"e\",\"steps\":[{\"id\":\"e\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}") };
        var result = await EngineStartup.CheckAsync(DbConfig("main"), store);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("schema is missing or older", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Db_OldSchema_MessageNamesSchemaAndPermissions()
    {
        var store = new FakeWorkflowStore { SchemaOk = false };
        var result = await EngineStartup.CheckAsync(DbConfig("main"), store);
        Assert.Contains(
            "The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\\ivr-schema.sql and check the permissions script.",
            result.Errors);
    }

    [Fact]
    public async Task Db_NotFound_IsRefused()
    {
        var store = new FakeWorkflowStore { Exists = false, SchemaOk = true };
        var result = await EngineStartup.CheckAsync(DbConfig("missing"), store);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("was not found in the database", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Db_NoPublishedVersion_IsRefused()
    {
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = null };
        var result = await EngineStartup.CheckAsync(DbConfig("main"), store);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("has no published version", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Db_InvalidDefinition_IsRefused()
    {
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished("{not json") };
        var result = await EngineStartup.CheckAsync(DbConfig("main"), store);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("is not valid", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Db_DatabaseSteps_AreAccepted()
    {
        const string json = "{\"schemaVersion\":1,\"name\":\"db\",\"startStepId\":\"check\",\"steps\":[{\"id\":\"check\",\"type\":\"CheckBlacklist\",\"settings\":{},\"next\":{\"allowed\":\"save\",\"blocked\":\"end\"}},{\"id\":\"save\",\"type\":\"SaveCallData\",\"settings\":{\"variables\":[\"CallerID\"]},\"next\":{\"success\":\"end\"}},{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}";
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(json) };
        var result = await EngineStartup.CheckAsync(DbConfig("main"), store);
        Assert.True(result.IsValid, string.Join(" | ", result.Errors));
        Assert.NotNull(result.Workflow);
        Assert.NotNull(result.Published);
        Assert.Equal(1, result.Published!.WorkflowId);
        Assert.Equal(1, result.Published.VersionNumber);
    }

    [Fact]
    public async Task Db_ValidWorkflow_IsAccepted()
    {
        const string json = "{\"schemaVersion\":1,\"name\":\"ok\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}";
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(json) };
        var result = await EngineStartup.CheckAsync(DbConfig("main"), store);
        Assert.True(result.IsValid, string.Join(" | ", result.Errors));
        Assert.NotNull(result.Workflow);
    }
}