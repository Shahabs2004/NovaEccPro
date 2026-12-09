using NovaIvr.Workflow;

namespace NovaIvr.Workflow.Tests;

public sealed class WorkflowInterpreterTests
{
    private static WorkflowInterpreter Interpreter(int stepLimit = WorkflowInterpreter.DefaultStepLimit)
        => new() { StepLimit = stepLimit };

    [Fact]
    public async Task DefaultFlow_NormalCall_PlaysTheStepsAndSavesTheCode()
    {
        var workflow = TestWorkflows.Default();
        var channel = new FakeCallChannel { CallerId = "0101" }.ReturnDigits("4321");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Null(result.Reason);
        Assert.Equal(
            new[] { "check-blacklist", "greeting", "collect-code", "describe-problem", "save-call-data", "goodbye", "hangup" },
            result.Steps.Select(s => s.StepId));
        Assert.Equal(
            new[] { "greeting", "describe-problem", "goodbye" },
            channel.PlayedAudio.Where(a => a is "greeting" or "describe-problem" or "goodbye"));

        Assert.Equal("4321", result.CallData["CallerCode"].AsText());
        Assert.Equal("call-1", result.CallData["CallId"].AsText());
        Assert.True(result.Steps.All(s => s.EndedAt >= s.StartedAt));
        Assert.All(result.Steps, s => Assert.False(string.IsNullOrEmpty(s.StepType)));
    }

    [Fact]
    public async Task DefaultFlow_BlockedCaller_HearsTheAnnouncementAndTheCallEnds()
    {
        var workflow = TestWorkflows.Default();
        var channel = new FakeCallChannel { Blacklisted = true };

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal(new[] { "check-blacklist", "blocked-announce", "blocked-hangup" }, result.Steps.Select(s => s.StepId));
        Assert.Equal(new[] { "blocked-announcement" }, channel.PlayedAudio);
        Assert.Empty(channel.CollectRequests);
        Assert.Empty(result.CallData);
    }

    [Fact]
    public async Task CollectDigits_NoInputThenRetry_TakesTheCodeOnTheSecondAttempt()
    {
        var workflow = TestWorkflows.Default();
        var channel = new FakeCallChannel().ReturnTimeouts(1).ReturnDigits("4321");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal(2, channel.CollectRequests.Count);
        Assert.Equal("4321", result.CallData["CallerCode"].AsText());
        Assert.Equal("success", result.Steps.Single(s => s.StepId == "collect-code").Outcome);
        Assert.Contains("describe-problem", result.Steps.Select(s => s.StepId));
    }

    [Fact]
    public async Task CollectDigits_NoInputAfterAllAttempts_TakesTheTimeoutOutcome()
    {
        var workflow = TestWorkflows.Default();
        var channel = new FakeCallChannel().ReturnTimeouts(3);

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal(3, channel.CollectRequests.Count);
        Assert.Equal("timeout", result.Steps.Single(s => s.StepId == "collect-code").Outcome);
        var stepIds = result.Steps.Select(s => s.StepId).ToArray();
        Assert.Contains("no-code", stepIds);
        Assert.DoesNotContain("describe-problem", stepIds);
    }

    [Fact]
    public async Task CollectDigits_InvalidLengthAfterAllAttempts_TakesTheInvalidOutcome()
    {
        var workflow = TestWorkflows.Default();
        var channel = new FakeCallChannel().ReturnDigits("12", "12", "12");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal(3, channel.CollectRequests.Count);
        Assert.Equal("invalid", result.Steps.Single(s => s.StepId == "collect-code").Outcome);
        Assert.Contains("no-code", result.Steps.Select(s => s.StepId));
    }

    [Fact]
    public async Task CallerHangsUpDuringPlayAudio_EndsTheRunWithoutAnException()
    {
        var workflow = TestWorkflows.Default();
        var channel = new FakeCallChannel
        {
            OnPlay = audio => audio == "greeting"
                ? throw new OperationCanceledException("the caller hung up")
                : Task.CompletedTask,
        };

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.CallerHungUp, result.Status);
        Assert.Equal(new[] { "check-blacklist", "greeting" }, result.Steps.Select(s => s.StepId));
    }

    [Fact]
    public async Task CallerHangsUpDuringCollectDigits_EndsTheRunWithTheSavedDataSoFar()
    {
        var workflow = WorkflowParser.Parse(TestWorkflows.CollectAndSave);
        var channel = new FakeCallChannel().ReturnDigits("9876");
        channel.OnPlay = _ => throw new OperationCanceledException("the caller hung up");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.CallerHungUp, result.Status);
        Assert.Equal(new[] { "collect", "save", "after" }, result.Steps.Select(s => s.StepId));
        Assert.Equal("9876", result.CallData["CallerCode"].AsText());
    }

    [Fact]
    public async Task CallerHangsUpDuringCollectDigits_AnswersCallerHungUp()
    {
        var workflow = TestWorkflows.Default();
        var channel = new FakeCallChannel().ReturnHangUp();

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.CallerHungUp, result.Status);
        Assert.Equal(1, channel.CollectRequests.Count);
        Assert.Empty(result.CallData);
    }

    [Theory]
    [InlineData("1234", "text", "equals", "\"1234\"", true)]
    [InlineData("1234", "text", "equals", "\"5678\"", false)]
    [InlineData("1234", "text", "notEquals", "\"5678\"", true)]
    [InlineData("1234", "text", "notEquals", "\"1234\"", false)]
    [InlineData("", "text", "isEmpty", null, true)]
    [InlineData("1234", "text", "isEmpty", null, false)]
    [InlineData("", "text", "notEmpty", null, false)]
    [InlineData("1234", "text", "notEmpty", null, true)]
    [InlineData("9", "number", "less", "10", true)]
    [InlineData("9", "number", "greater", "10", false)]
    [InlineData("9", "text", "less", "10", true)]
    [InlineData("abc", "text", "less", "\"abd\"", true)]
    public async Task Compare_TakesTheBranchOfTheOperator(
        string setValue,
        string setType,
        string operatorName,
        string? compareValueJson,
        bool expectedTrue)
    {
        var workflow = TestWorkflows.CompareFlow(setValue, setType, operatorName, compareValueJson);
        var channel = new FakeCallChannel();

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal(expectedTrue ? "true" : "false", result.Steps.Single(s => s.StepId == "cmp").Outcome);
        Assert.Equal(expectedTrue ? "yes-audio" : "no-audio", Assert.Single(channel.PlayedAudio));
    }

    [Fact]
    public async Task TwoRunsAtTheSameTime_KeepTheirOwnVariables()
    {
        var workflow = WorkflowParser.Parse(TestWorkflows.CollectAndSave);
        var gate = new TaskCompletionSource();
        var first = new FakeCallChannel { CallId = "call-a", CallerId = "0100", Gate = gate }.ReturnDigits("1111");
        var second = new FakeCallChannel { CallId = "call-b", CallerId = "0200", Gate = gate }.ReturnDigits("2222");

        var firstRun = Interpreter().RunAsync(workflow, first);
        var secondRun = Interpreter().RunAsync(workflow, second);

        await Task.Delay(50);
        gate.SetResult();

        var results = await Task.WhenAll(firstRun, secondRun);

        Assert.All(results, r => Assert.Equal(WorkflowRunStatus.Completed, r.Status));
        Assert.Equal("1111", results[0].CallData["CallerCode"].AsText());
        Assert.Equal("2222", results[1].CallData["CallerCode"].AsText());
        Assert.NotEqual(results[0].CallData["CallerCode"].AsText(), results[1].CallData["CallerCode"].AsText());
    }

    [Fact]
    public async Task StepLimit_StopsARunawayWorkflowWithFailed()
    {
        // A cycle the validator would reject, run without validation.
        var workflow = new WorkflowDefinition
        {
            Name = "runaway",
            StartStepId = "a",
            Steps =
            {
                new WorkflowStep { Id = "a", Type = WorkflowStepTypes.PlayAudio, Settings = { ["audio"] = System.Text.Json.JsonSerializer.SerializeToElement("loop") }, Next = { ["success"] = "b" } },
                new WorkflowStep { Id = "b", Type = WorkflowStepTypes.PlayAudio, Settings = { ["audio"] = System.Text.Json.JsonSerializer.SerializeToElement("loop") }, Next = { ["success"] = "a" } },
            },
        };

        var result = await Interpreter(stepLimit: 10).RunAsync(workflow, new FakeCallChannel());

        Assert.Equal(WorkflowRunStatus.Failed, result.Status);
        Assert.Contains("step limit", result.Reason);
        Assert.Equal(10, result.Steps.Count);
    }

    [Fact]
    public async Task AStepThatDoesNotExist_FailsWithAClearReason()
    {
        var workflow = new WorkflowDefinition
        {
            StartStepId = "missing",
            Steps = { new WorkflowStep { Id = "hangup", Type = WorkflowStepTypes.HangUp } },
        };

        var result = await Interpreter().RunAsync(workflow, new FakeCallChannel());

        Assert.Equal(WorkflowRunStatus.Failed, result.Status);
        Assert.Contains("missing", result.Reason);
    }
}
