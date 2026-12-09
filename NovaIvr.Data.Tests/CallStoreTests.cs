namespace NovaIvr.Data.Tests;

public sealed class CallStoreTests : IvrSqlTestBase
{
    private static readonly DateTime Start = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);

    [SqlFact]
    public async Task StartThenFinishKeepsTheWholeCall()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");
        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);
        await Store.PublishAsync(workflowId);

        var id = await Store.StartCallAsync(new CallData
        {
            SipCallId = "call-one@test",
            CallerNumber = "09120000001",
            CalledNumber = "1000",
            StartUtc = Start,
            WorkflowId = workflowId,
            WorkflowVersion = 1,
        });

        Assert.NotEqual(Guid.Empty, id);

        var started = await Store.GetCallAsync(id);
        Assert.NotNull(started);
        Assert.Null(started!.Status);
        Assert.Null(started.EndUtc);
        Assert.Empty(started.Variables);

        await Store.FinishCallAsync(new CallData
        {
            Id = id,
            SipCallId = "call-one@test",
            Status = CallStatus.Completed,
            AnswerUtc = Start.AddSeconds(1),
            EndUtc = Start.AddSeconds(21),
            DurationSeconds = 20,
            EndReason = "The workflow ended at HangUp.",
            Variables =
            {
                new CallVariable("CallerCode", "text", "کد شعبه ۱۲۳۴"),
                new CallVariable("Attempts", "number", "2"),
                new CallVariable("IsBlacklisted", "bool", "false"),
            },
            Events =
            {
                new CallEvent(Start.AddSeconds(1), "greeting", "PlayAudio", "success"),
                new CallEvent(Start.AddSeconds(18), "end", "HangUp", null),
            },
        });

        var finished = await Store.GetCallAsync(id);
        Assert.NotNull(finished);
        Assert.Equal("call-one@test", finished!.SipCallId);
        Assert.Equal("09120000001", finished.CallerNumber);
        Assert.Equal("1000", finished.CalledNumber);
        Assert.Equal(Start, finished.StartUtc);
        Assert.Equal(Start.AddSeconds(1), finished.AnswerUtc);
        Assert.Equal(Start.AddSeconds(21), finished.EndUtc);
        Assert.Equal(20, finished.DurationSeconds);
        Assert.Equal(CallStatus.Completed, finished.Status);
        Assert.Equal("The workflow ended at HangUp.", finished.EndReason);
        Assert.Equal(workflowId, finished.WorkflowId);
        Assert.Equal(1, finished.WorkflowVersion);

        Assert.Equal(3, finished.Variables.Count);
        Assert.Equal("کد شعبه ۱۲۳۴", finished.Variables[0].Value);
        Assert.Equal("text", finished.Variables[0].Type);
        Assert.Equal("2", finished.Variables[1].Value);
        Assert.Equal("false", finished.Variables[2].Value);

        Assert.Equal(2, finished.Events.Count);
        Assert.Equal("greeting", finished.Events[0].StepId);
        Assert.Equal("PlayAudio", finished.Events[0].StepType);
        Assert.Equal("success", finished.Events[0].Outcome);
        Assert.Null(finished.Events[1].Outcome);
        Assert.Equal(Start.AddSeconds(18), finished.Events[1].TimeUtc);
    }

    [SqlFact]
    public async Task SaveCallWritesTheCallItsVariablesAndItsEvents()
    {
        var id = Guid.NewGuid();

        var saved = await Store.SaveCallAsync(new CallData
        {
            Id = id,
            SipCallId = "call-two@test",
            CallerNumber = "09120000002",
            CalledNumber = "1000",
            StartUtc = Start,
            AnswerUtc = Start.AddSeconds(1),
            EndUtc = Start.AddSeconds(9),
            DurationSeconds = 8,
            Status = CallStatus.CallerHungUp,
            EndReason = "The caller hung up.",
            Variables = { new CallVariable("CallerCode", "text", "4321") },
            Events = { new CallEvent(Start.AddSeconds(8), "greeting", "PlayAudio", "hungUp") },
        });

        Assert.Equal(id, saved);

        var read = await Store.GetCallAsync(id);
        Assert.NotNull(read);
        Assert.Equal(CallStatus.CallerHungUp, read!.Status);
        Assert.Single(read.Variables);
        Assert.Single(read.Events);
    }

    [SqlFact]
    public async Task SaveCallIsOneTransaction()
    {
        var id = Guid.NewGuid();

        // The event has no step id, which the table does not allow, so nothing of this call is kept.
        await Assert.ThrowsAnyAsync<Exception>(() => Store.SaveCallAsync(new CallData
        {
            Id = id,
            SipCallId = "call-three@test",
            StartUtc = Start,
            Status = CallStatus.Completed,
            Variables = { new CallVariable("CallerCode", "text", "4321") },
            Events = { new CallEvent(Start, null!, "PlayAudio", "success") },
        }));

        Assert.Null(await Store.GetCallAsync(id));
    }

    [SqlFact]
    public async Task ACallNeedsAWorkflowThatExists()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => Store.SaveCallAsync(new CallData
        {
            Id = Guid.NewGuid(),
            SipCallId = "call-four@test",
            StartUtc = Start,
            Status = CallStatus.Failed,
            WorkflowId = 9999,
            WorkflowVersion = 1,
        }));
    }

    [SqlFact]
    public async Task FinishOfAMissingCallIsRefused()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.FinishCallAsync(new CallData
        {
            Id = Guid.NewGuid(),
            Status = CallStatus.Completed,
            EndUtc = Start,
        }));
    }

    [SqlFact]
    public async Task GetOfAnUnknownCallIsNull()
        => Assert.Null(await Store.GetCallAsync(Guid.NewGuid()));

    [SqlFact]
    public async Task ManyCallsAreKeptApart()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        await Store.SaveCallAsync(new CallData
        {
            Id = first,
            SipCallId = "a@test",
            CallerNumber = "09120000003",
            StartUtc = Start,
            Status = CallStatus.Completed,
            Variables = { new CallVariable("CallerCode", "text", "1111") },
        });

        await Store.SaveCallAsync(new CallData
        {
            Id = second,
            SipCallId = "b@test",
            CallerNumber = "09120000003",
            StartUtc = Start.AddMinutes(1),
            Status = CallStatus.Failed,
            Variables = { new CallVariable("CallerCode", "text", "2222") },
        });

        Assert.Equal("1111", (await Store.GetCallAsync(first))!.Variables.Single().Value);
        Assert.Equal("2222", (await Store.GetCallAsync(second))!.Variables.Single().Value);
        Assert.Equal(CallStatus.Failed, (await Store.GetCallAsync(second))!.Status);
    }
}
