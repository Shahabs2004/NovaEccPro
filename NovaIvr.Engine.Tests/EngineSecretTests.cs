using System.Net;
using System.Net.Sockets;
using NovaIvr.Data;

namespace NovaIvr.Engine.Tests;

public sealed class EngineSecretTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-engine-secret-{Guid.NewGuid():N}");
    private readonly string? _previousEnv;

    public EngineSecretTests()
    {
        Directory.CreateDirectory(_root);
        _previousEnv = Environment.GetEnvironmentVariable("NOVAIVR_CONNECTION_STRING");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", _previousEnv);
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string WriteSettings(string workflowSource, string workflowName)
    {
        var path = Path.Combine(_root, $"settings-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["listenIp"] = "127.0.0.1",
            ["sipPort"] = 0 == 0 ? 5060 : 5060,
            ["mediaIp"] = "127.0.0.1",
            ["rtpPortStart"] = 20000,
            ["rtpPortEnd"] = 20100,
            ["allowedPeers"] = new[] { "127.0.0.0/8" },
            ["acceptedNumbers"] = new[] { "888" },
            ["audioFolder"] = _root,
            ["workflowFile"] = "sample-workflow.json",
            ["recordingsFolder"] = Path.Combine(_root, "Recordings"),
            ["logLevel"] = "None",
            ["workflowSource"] = workflowSource,
            ["workflowName"] = workflowName,
        }));
        return path;
    }

    private static int BindBusyPort(out UdpClient holder)
    {
        holder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)holder.Client.LocalEndPoint!).Port;
    }

    private async Task<string> RunProgramAsync(string settingsPath)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var capturedOut = new StringWriter();
        var capturedError = new StringWriter();
        Console.SetOut(capturedOut);
        Console.SetError(capturedError);
        try
        {
            await Program.Main(new[] { settingsPath });
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        return capturedOut.ToString() + capturedError.ToString();
    }

    private static async Task<string> RunMainAsync(params string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var capturedOut = new StringWriter();
        var capturedError = new StringWriter();
        Console.SetOut(capturedOut);
        Console.SetError(capturedError);
        try
        {
            await Program.Main(args);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        return capturedOut.ToString() + capturedError.ToString();
    }

    private static void AssertSecretNotInLogs(string secret, string whole)
    {
        var logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");
        if (!Directory.Exists(logDirectory))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(logDirectory, "*.log"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain(secret, text);
            Assert.DoesNotContain(whole, text);
        }
    }

    [Fact]
    public async Task Secret_Unreachable_DoesNotLeakConnectionString()
    {
        const string fakePassword = "P@ssw0rd!Secret-99";
        const string fakeConnStr = $"Server=127.0.0.1,1;Database=NovaIvr;User Id=sa;Password={fakePassword};Encrypt=True;TrustServerCertificate=False;Connection Timeout=2";
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", fakeConnStr);

        var settings = WriteSettings("Database", "main");
        var output = await RunProgramAsync(settings);

        Assert.DoesNotContain(fakePassword, output);
        Assert.DoesNotContain(fakeConnStr, output);
    }

    [Fact]
    public async Task Secret_MissingName_DoesNotLeakConnectionString()
    {
        const string fakePassword = "P@ssw0rd!Secret-99";
        const string fakeConnStr = $"Server=127.0.0.1,1;Database=NovaIvr;User Id=sa;Password={fakePassword};Encrypt=True;TrustServerCertificate=False;Connection Timeout=2";
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", fakeConnStr);

        var settings = WriteSettings("Database", "");
        var output = await RunProgramAsync(settings);

        Assert.Contains("workflowName is required", output);
        Assert.DoesNotContain(fakePassword, output);
        Assert.DoesNotContain(fakeConnStr, output);
    }

    [Fact]
    public async Task Secret_MalformedConnectionString_DoesNotLeak()
    {
        const string fakePassword = "Secret-123";
        const string fakeConnStr = "Password=Secret-123;;Server";
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", fakeConnStr);

        var settings = WriteSettings("Database", "main");
        var output = await RunProgramAsync(settings);

        Assert.Contains("connection string is not valid", output);
        Assert.DoesNotContain(fakePassword, output);
        Assert.DoesNotContain(fakeConnStr, output);
        AssertSecretNotInLogs(fakePassword, fakeConnStr);
    }

    [Fact]
    public async Task Secret_MalformedConnectionString_Import_DoesNotLeak()
    {
        const string fakePassword = "Secret-123";
        const string fakeConnStr = "Password=Secret-123;;Server";
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", fakeConnStr);

        var workflowPath = Path.Combine(_root, "workflow.json");
        File.WriteAllText(workflowPath,
            "{\"schemaVersion\":1,\"name\":\"ok\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}");

        var output = await RunMainAsync("--import-workflow", workflowPath, "--name", "main");

        Assert.Contains("connection string is not valid", output);
        Assert.DoesNotContain(fakePassword, output);
        Assert.DoesNotContain(fakeConnStr, output);
        AssertSecretNotInLogs(fakePassword, fakeConnStr);
    }

    [Fact]
    public async Task Secret_Unreachable_NamesServerAndDatabase_NotCredentials()
    {
        const string fakePassword = "P@ssw0rd!Secret-98";
        const string fakeConnStr = $"Server=127.0.0.1,1;Database=NovaIvrLookup;User Id=sa;Password={fakePassword};Encrypt=True;TrustServerCertificate=False;Connection Timeout=2";
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", fakeConnStr);

        var settings = WriteSettings("Database", "main");
        var output = await RunProgramAsync(settings);

        Assert.Contains("127.0.0.1,1", output);
        Assert.Contains("NovaIvrLookup", output);
        Assert.DoesNotContain(fakePassword, output);
        Assert.DoesNotContain(fakeConnStr, output);
        AssertSecretNotInLogs(fakePassword, fakeConnStr);
    }

    [Fact]
    public async Task Secret_MissingConnectionString_DoesNotLeak()
    {
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);
        // ensure no local file
        var settings = WriteSettings("Database", "main");
        var output = await RunProgramAsync(settings);
        Assert.Contains("connection string is missing", output);
    }

    [Fact]
    public async Task Secret_Unreachable_ShowsSqlErrorNumberAndText_NotPassword()
    {
        const string fakePassword = "P@ssw0rd!Secret-97";
        const string fakeConnStr = $"Server=127.0.0.1,1;Database=NovaIvrLookup;User Id=sa;Password={fakePassword};Encrypt=True;TrustServerCertificate=False;Connection Timeout=2";
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", fakeConnStr);

        var settings = WriteSettings("Database", "main");
        var output = await RunProgramAsync(settings);

        Assert.Matches(new System.Text.RegularExpressions.Regex(@"SQL error -?\d+: \S"), output);
        Assert.Contains("could not be reached or a command failed", output);
        Assert.DoesNotContain(fakePassword, output);
        Assert.DoesNotContain(fakeConnStr, output);
        AssertSecretNotInLogs(fakePassword, fakeConnStr);
    }

    [Fact]
    public async Task Secret_Import_Unreachable_ShowsSqlErrorDetail_NotPassword()
    {
        const string fakePassword = "P@ssw0rd!Secret-96";
        const string fakeConnStr = $"Server=127.0.0.1,1;Database=NovaIvrLookup;User Id=sa;Password={fakePassword};Encrypt=True;TrustServerCertificate=False;Connection Timeout=2";
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", fakeConnStr);
        var workflowPath = Path.Combine(_root, "workflow.json");
        File.WriteAllText(workflowPath,
            "{\"schemaVersion\":1,\"name\":\"ok\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}");

        var output = await RunMainAsync("--import-workflow", workflowPath, "--name", "main");

        Assert.Contains("SQL error", output);
        Assert.Matches(new System.Text.RegularExpressions.Regex(@"SQL error -?\d+: \S"), output);
        Assert.Contains("127.0.0.1,1", output);
        Assert.Contains("NovaIvrLookup", output);
        Assert.DoesNotContain(fakePassword, output);
        Assert.DoesNotContain(fakeConnStr, output);
        AssertSecretNotInLogs(fakePassword, fakeConnStr);
    }

    [Fact]
    public async Task Secret_BlacklistAdd_Unreachable_ShowsSqlErrorDetail_NotPassword()
    {
        const string fakePassword = "P@ssw0rd!Secret-95";
        const string fakeConnStr = $"Server=127.0.0.1,1;Database=NovaIvrLookup;User Id=sa;Password={fakePassword};Encrypt=True;TrustServerCertificate=False;Connection Timeout=2";
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", fakeConnStr);

        var output = await RunMainAsync("--blacklist-add", "1000", "--note", "test");

        Assert.Contains("SQL error", output);
        Assert.Matches(new System.Text.RegularExpressions.Regex(@"SQL error -?\d+: \S"), output);
        Assert.Contains("127.0.0.1,1", output);
        Assert.Contains("NovaIvrLookup", output);
        Assert.DoesNotContain(fakePassword, output);
        Assert.DoesNotContain(fakeConnStr, output);
        AssertSecretNotInLogs(fakePassword, fakeConnStr);
    }

    [Fact]
    public async Task Secret_BlacklistList_MalformedConnectionString_NotLeaked()
    {
        const string fakePassword = "Secret-123";
        const string fakeConnStr = "Password=Secret-123;;Server";
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", fakeConnStr);

        var output = await RunMainAsync("--blacklist-list");

        Assert.Contains("connection string is not valid", output);
        Assert.DoesNotContain(fakePassword, output);
        Assert.DoesNotContain(fakeConnStr, output);
        AssertSecretNotInLogs(fakePassword, fakeConnStr);
    }

    [Fact]
    public void Secret_Redaction_FakePasswordInSqlErrorText_IsReplaced_NumberAndTextStay()
    {
        const string fakePassword = "P@ssw0rd!FakeSql-77";
        const string fakeConnStr = $"Server=127.0.0.1,1;Database=NovaIvr;User Id=sa;Password={fakePassword};Encrypt=True;TrustServerCertificate=False";
        var errorText = $"Login failed for user 'sa'. Attempt: {fakeConnStr}. Password was {fakePassword}.";

        var error = IvrStore.CreateSqlErrorException(
            "127.0.0.1,1", "NovaIvr", 18456, errorText, null, fakePassword, fakeConnStr);

        Assert.Equal(18456, error.SqlErrorNumber);
        Assert.Contains("18456", error.Message);
        Assert.Contains("Login failed for user 'sa'.", error.Message);
        Assert.Contains("***", error.Message);
        Assert.DoesNotContain(fakePassword, error.Message);
        Assert.DoesNotContain(fakeConnStr, error.Message);
        Assert.NotNull(error.SqlErrorText);
        Assert.Contains("Login failed for user 'sa'.", error.SqlErrorText!);
        Assert.DoesNotContain(fakePassword, error.SqlErrorText!);
        Assert.DoesNotContain(fakeConnStr, error.SqlErrorText!);
    }
}