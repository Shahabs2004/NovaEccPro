using NovaIvr.Data;
using NovaIvr.Engine;

namespace NovaIvr.Engine.Tests;

public sealed class RouteCommandTests : IDisposable
{
    private readonly string? _previousEnv;

    public RouteCommandTests()
    {
        _previousEnv = Environment.GetEnvironmentVariable("NOVAIVR_CONNECTION_STRING");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", _previousEnv);
    }

    private static async Task<(int ExitCode, string Output)> RunMainAsync(params string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var capturedOut = new StringWriter();
        var capturedError = new StringWriter();
        Console.SetOut(capturedOut);
        Console.SetError(capturedError);
        int exitCode;
        try
        {
            exitCode = await Program.Main(args);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        return (exitCode, capturedOut.ToString() + capturedError.ToString());
    }

    private static async Task<(int ExitCode, string Output)> RunWithStoreAsync(FakeWorkflowStore store, params string[] args)
    {
        var previous = Program.RouteStoreOverride;
        Program.RouteStoreOverride = () => store;
        try
        {
            return await RunMainAsync(args);
        }
        finally
        {
            Program.RouteStoreOverride = previous;
        }
    }

    private static WorkflowSummary Workflow(int id, string name) =>
        new(id, name, null, false, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task RouteCmd_List_Empty_Routes_PrintsEmptyMessage()
    {
        var store = new FakeWorkflowStore();
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-list");
        Assert.Equal(0, exitCode);
        Assert.Contains("The route table is empty.", output);
    }

    [Fact]
    public async Task RouteCmd_List_Entries_PrintsRows()
    {
        var store = new FakeWorkflowStore
        {
            EntryPoints = new[]
            {
                new EntryPoint("1000", 1, "main", true),
                new EntryPoint("2000", 2, "sales", false),
            },
        };
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-list");
        Assert.Equal(0, exitCode);
        Assert.Contains("1000\tmain\tenabled", output);
        Assert.Contains("2000\tsales\tdisabled", output);
    }

    [Fact]
    public async Task RouteCmd_Add_KnownWorkflow_AddsEnabledRoute()
    {
        var store = new FakeWorkflowStore { Workflows = new[] { Workflow(1, "main") } };
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-add", "1000", "main");
        Assert.Equal(0, exitCode);
        Assert.Contains("Routed 1000 to main.", output);
        var route = Assert.Single(store.EntryPoints);
        Assert.Equal("1000", route.CalledNumber);
        Assert.Equal("main", route.WorkflowName);
        Assert.True(route.Enabled);
    }

    [Fact]
    public async Task RouteCmd_Add_UnknownWorkflow_ShowsError()
    {
        var store = new FakeWorkflowStore { Workflows = new[] { Workflow(1, "main") } };
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-add", "1000", "missing");
        Assert.Equal(1, exitCode);
        Assert.Contains("Error: Workflow 'missing' was not found.", output);
        Assert.Empty(store.EntryPoints);
    }

    [Fact]
    public async Task RouteCmd_Remove_RoutedNumber_RemovesRoute()
    {
        var store = new FakeWorkflowStore { EntryPoints = new[] { new EntryPoint("1000", 1, "main", true) } };
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-remove", "1000");
        Assert.Equal(0, exitCode);
        Assert.Contains("Removed route for 1000.", output);
        Assert.Empty(store.EntryPoints);
    }

    [Fact]
    public async Task RouteCmd_Remove_UnknownNumber_ShowsError()
    {
        var store = new FakeWorkflowStore();
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-remove", "1000");
        Assert.Equal(1, exitCode);
        Assert.Contains("Error: The number '1000' is not routed.", output);
    }

    [Fact]
    public async Task RouteCmd_Enable_DisabledRoute_EnablesRoute()
    {
        var store = new FakeWorkflowStore { EntryPoints = new[] { new EntryPoint("1000", 1, "main", false) } };
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-enable", "1000");
        Assert.Equal(0, exitCode);
        Assert.Contains("Enabled route for 1000.", output);
        Assert.True(Assert.Single(store.EntryPoints).Enabled);
    }

    [Fact]
    public async Task RouteCmd_Enable_UnknownNumber_ShowsError()
    {
        var store = new FakeWorkflowStore();
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-enable", "1000");
        Assert.Equal(1, exitCode);
        Assert.Contains("Error: The number '1000' is not routed.", output);
    }

    [Fact]
    public async Task RouteCmd_Disable_EnabledRoute_DisablesRoute()
    {
        var store = new FakeWorkflowStore { EntryPoints = new[] { new EntryPoint("1000", 1, "main", true) } };
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-disable", "1000");
        Assert.Equal(0, exitCode);
        Assert.Contains("Disabled route for 1000.", output);
        Assert.False(Assert.Single(store.EntryPoints).Enabled);
    }

    [Fact]
    public async Task RouteCmd_Disable_UnknownNumber_ShowsError()
    {
        var store = new FakeWorkflowStore();
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-disable", "1000");
        Assert.Equal(1, exitCode);
        Assert.Contains("Error: The number '1000' is not routed.", output);
    }

    [Fact]
    public async Task RouteCmd_SchemaMissing_ShowsSchemaError()
    {
        var store = new FakeWorkflowStore { SchemaOk = false };
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-list");
        Assert.Equal(1, exitCode);
        Assert.Contains("The database schema is missing", output);
    }

    [Fact]
    public async Task RouteCmd_DatabaseFailure_ShowsNotReachableError()
    {
        var store = new FakeWorkflowStore { ThrowOnAccess = new IvrStoreException("boom") };
        var (exitCode, output) = await RunWithStoreAsync(store, "--route-list");
        Assert.Equal(1, exitCode);
        Assert.Contains("Error: The database is not reachable: boom", output);
    }

    [Fact]
    public async Task RouteCmd_Add_MissingArgs_ShowsUsage()
    {
        var (exitCode, output) = await RunMainAsync("--route-add");
        Assert.Equal(2, exitCode);
        Assert.Contains("Usage", output);
    }

    [Fact]
    public async Task RouteCmd_Remove_MissingNumber_ShowsUsage()
    {
        var (exitCode, output) = await RunMainAsync("--route-remove");
        Assert.Equal(2, exitCode);
        Assert.Contains("Usage", output);
    }

    [Fact]
    public async Task RouteCmd_Enable_MissingNumber_ShowsUsage()
    {
        var (exitCode, output) = await RunMainAsync("--route-enable");
        Assert.Equal(2, exitCode);
        Assert.Contains("Usage", output);
    }

    [Fact]
    public async Task RouteCmd_Disable_MissingNumber_ShowsUsage()
    {
        var (exitCode, output) = await RunMainAsync("--route-disable");
        Assert.Equal(2, exitCode);
        Assert.Contains("Usage", output);
    }

    [Fact]
    public async Task RouteCmd_List_MissingConnectionString_ShowsError()
    {
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);
        var (exitCode, output) = await RunMainAsync("--route-list");
        Assert.Equal(1, exitCode);
        Assert.Contains("connection string is missing", output);
    }
}
