using NovaIvr.Data;
using NovaIvr.Engine;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineSqlErrorLogTests : IDisposable
{
    private const string FakePassword = "FakeSecret-Pw-77";
    private const string FakeLogin = "fake_engine_login";
    private const string FakeServer = "FakeSqlHost";
    private const string FakeDatabase = "NovaIvrFake";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-engine-sqlerr-{Guid.NewGuid():N}");

    public EngineSqlErrorLogTests()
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

    private static IvrStoreException FakePermissionError()
    {
        var connectionString =
            $"Server={FakeServer};Database={FakeDatabase};User Id={FakeLogin};Password={FakePassword};";
        var sqlText =
            "The SELECT permission was denied on the object 'CallEvent', database 'NovaIvrFake', schema 'dbo'. " +
            "Connection: " + connectionString;
        return IvrStore.CreateSqlErrorException(
            FakeServer, FakeDatabase, 229, sqlText, null, FakePassword, connectionString);
    }

    private static WorkflowDefinition SimpleWorkflow()
    {
        const string json = "{\"schemaVersion\":1,\"name\":\"log\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}";
        return WorkflowParser.Parse(json);
    }

    private string ReadSingleLog()
    {
        var logDirectory = Path.Combine(_root, "logs");
        var file = Directory.GetFiles(logDirectory).Single();
        return File.ReadAllText(file);
    }

    [Fact]
    public async Task CallSave_SqlPermissionError_LogsNumberAndRedactedTextOnly()
    {
        var failure = FakePermissionError();
        var store = new FakeCallStore { StartFailure = failure, SaveFailure = failure };
        using var log = new SipLog(
            Path.Combine(_root, "logs"),
            "Information",
            new SipLogOptions { FilePrefix = "nova-ivr-engine-" });

        var recorder = new EngineCallRecorder(store, "sip-log-1", "5551", "1000", log, null);
        recorder.Start();
        await recorder.FinishAsync(
            new WorkflowRunResult(
                WorkflowRunStatus.Completed,
                Array.Empty<StepExecution>(),
                new Dictionary<string, WorkflowValue>(),
                null),
            DateTime.UtcNow);
        log.Dispose();

        var text = ReadSingleLog();
        var errorLine = Assert.Single(text.Split('\n')
            .Where(line => line.Contains("call data was not saved", StringComparison.Ordinal)));
        Assert.Contains(
            "call data was not saved: SQL error 229: The SELECT permission was denied on the object 'CallEvent', database 'NovaIvrFake', schema 'dbo'.",
            errorLine);
        Assert.DoesNotContain(FakePassword, errorLine);
        Assert.DoesNotContain(FakeLogin, errorLine);
        Assert.DoesNotContain(FakeServer, errorLine);
        Assert.DoesNotContain("Password=", errorLine, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RejectedCallSave_SqlPermissionError_LogsNumberAndRedactedTextOnly()
    {
        var failure = FakePermissionError();
        var store = new FakeCallStore { SaveFailure = failure };
        var snapshot = new EngineWorkflowSnapshot(
            SimpleWorkflow(),
            null,
            new Dictionary<string, string> { ["7001"] = "other" });
        using var log = new SipLog(
            Path.Combine(_root, "logs"),
            "Information",
            new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var handler = new EngineCallHandler(
            new EngineWorkflowHolder(snapshot),
            new EngineCallSettings { UnknownNumberBehavior = "Reject" },
            null,
            store);

        await handler.HandleAsync(
            new FakeCallContext { CallerId = "5551", CalledNumber = "9999", Log = log },
            CancellationToken.None);
        log.Dispose();

        var text = ReadSingleLog();
        var errorLine = Assert.Single(text.Split('\n')
            .Where(line => line.Contains("rejected call data was not saved", StringComparison.Ordinal)));
        Assert.Contains("SQL error 229: The SELECT permission was denied on the object 'CallEvent'", errorLine);
        Assert.DoesNotContain(FakePassword, errorLine);
        Assert.DoesNotContain(FakeLogin, errorLine);
        Assert.DoesNotContain(FakeServer, errorLine);
    }

    [Fact]
    public void Describe_PlainException_KeepsTypeAndMessageAndRedactsCredentials()
    {
        var text = EngineDatabaseError.Describe(
            new InvalidOperationException($"boom Server={FakeServer};User Id={FakeLogin};Password={FakePassword};"));

        Assert.Contains("InvalidOperationException: boom", text);
        Assert.Contains("Password=***", text);
        Assert.DoesNotContain(FakePassword, text);
        Assert.DoesNotContain(FakeLogin, text);
    }
}
