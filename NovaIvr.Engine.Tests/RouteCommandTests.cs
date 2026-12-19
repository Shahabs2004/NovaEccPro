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
