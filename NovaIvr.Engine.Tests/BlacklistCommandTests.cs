using NovaIvr.Engine;

namespace NovaIvr.Engine.Tests;

public sealed class BlacklistCommandTests : IDisposable
{
    private readonly string? _previousEnv;

    public BlacklistCommandTests()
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
    public async Task BlacklistCmd_Add_MissingNumber_ShowsUsage()
    {
        var (exitCode, output) = await RunMainAsync("--blacklist-add");

        Assert.Equal(2, exitCode);
        Assert.Contains("Usage", output);
        Assert.Contains("--blacklist-add <number>", output);
    }

    [Fact]
    public async Task BlacklistCmd_Remove_MissingNumber_ShowsUsage()
    {
        var (exitCode, output) = await RunMainAsync("--blacklist-remove");

        Assert.Equal(2, exitCode);
        Assert.Contains("Usage", output);
        Assert.Contains("--blacklist-remove <number>", output);
    }

    [Fact]
    public async Task BlacklistCmd_List_MissingConnectionString_ShowsError()
    {
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var (exitCode, output) = await RunMainAsync("--blacklist-list");

        Assert.Equal(1, exitCode);
        Assert.Contains("connection string is missing", output);
    }
}
