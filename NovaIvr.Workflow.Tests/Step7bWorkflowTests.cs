using NovaIvr.Workflow;

namespace NovaIvr.Workflow.Tests;

public sealed class Step7bWorkflowTests
{
    private static WorkflowInterpreter Interpreter() => new();

    private static string CollectWorkflow(string settings)
        => $$"""
            {
              "schemaVersion": 1,
              "name": "collect",
              "startStepId": "collect",
              "steps": [
                { "id": "collect", "type": "CollectDigits",
                  "settings": { "prompt": "Code.wav", "endKey": "#", "output": "CallerCode", "minDigits": 4, "maxDigits": 4, {{settings}} },
                  "next": { "success": "end", "timeout": "end", "invalid": "end" } },
                { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
              ]
            }
            """;

    [Fact]
    public async Task W1_CollectDigits_UsesRetryPromptOnAttemptTwoAndLater()
    {
        var workflow = WorkflowParser.Parse(CollectWorkflow(
            "\"retryPrompt\": \"CodeRetry.wav\", \"maxAttempts\": 3, \"timeoutSeconds\": 5"));
        var channel = new FakeCallChannel().ReturnDigits("12", "", "1856");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal("success", result.Steps.Single(s => s.StepId == "collect").Outcome);
        Assert.Equal(3, channel.CollectRequests.Count);
        Assert.Equal("Code.wav", channel.CollectRequests[0].Prompt);
        Assert.Equal("CodeRetry.wav", channel.CollectRequests[1].Prompt);
        Assert.Equal("CodeRetry.wav", channel.CollectRequests[2].Prompt);
        Assert.All(channel.CollectRequests, r => Assert.Equal("0123456789", r.AllowedDigits));
    }

    [Fact]
    public async Task W2_CollectDigits_WithoutRetryPrompt_PlaysNormalPromptAgain()
    {
        var workflow = WorkflowParser.Parse(CollectWorkflow("\"maxAttempts\": 2, \"timeoutSeconds\": 5"));
        var channel = new FakeCallChannel().ReturnTimeouts(1).ReturnDigits("1856");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal(2, channel.CollectRequests.Count);
        Assert.Equal("Code.wav", channel.CollectRequests[0].Prompt);
        Assert.Equal("Code.wav", channel.CollectRequests[1].Prompt);
    }

    [Fact]
    public async Task W3_CollectDigits_ReceivedEmptyDigits_IsTheInvalidOutcome()
    {
        var workflow = WorkflowParser.Parse(CollectWorkflow("\"maxAttempts\": 1, \"timeoutSeconds\": 5"));
        var channel = new FakeCallChannel().ReturnDigits("");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal("invalid", result.Steps.Single(s => s.StepId == "collect").Outcome);
    }

    [Fact]
    public async Task W4_CollectDigits_PartialDigitsThenTimeout_IsInvalidNotSuccess()
    {
        // The adapter contract returns Received("") when an attempt timed out after partial digits.
        // A short Received("12") is rejected by the length check in the same way.
        foreach (var received in new[] { "", "12" })
        {
            var workflow = WorkflowParser.Parse(CollectWorkflow("\"maxAttempts\": 1, \"timeoutSeconds\": 5"));
            var channel = new FakeCallChannel().ReturnDigits(received);

            var result = await Interpreter().RunAsync(workflow, channel);

            Assert.Equal(WorkflowRunStatus.Completed, result.Status);
            Assert.Equal("invalid", result.Steps.Single(s => s.StepId == "collect").Outcome);
            Assert.DoesNotContain("CallerCode", result.CallData.Keys);
        }
    }

    [Fact]
    public async Task W5_Menu_RequestAllowsDigitsHashStar_AndChoosesRetryPrompt()
    {
        var json = """
            {
              "schemaVersion": 1,
              "name": "menu",
              "startStepId": "menu",
              "steps": [
                { "id": "menu", "type": "Menu",
                  "settings": { "prompt": "greeting.wav", "retryPrompt": "greeting.wav", "keys": [ "1", "#", "*" ], "timeoutSeconds": 5, "maxAttempts": 2 },
                  "next": { "1": "end", "#": "end", "*": "end", "timeout": "end", "invalid": "end" } },
                { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
              ]
            }
            """;
        var workflow = WorkflowParser.Parse(json);
        var channel = new FakeCallChannel().ReturnTimeouts(1).ReturnDigits("#");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal("#", result.Steps.Single(s => s.StepId == "menu").Outcome);
        Assert.Equal(2, channel.CollectRequests.Count);
        Assert.Equal("greeting.wav", channel.CollectRequests[0].Prompt);
        Assert.Equal("greeting.wav", channel.CollectRequests[1].Prompt);
        Assert.All(channel.CollectRequests, r =>
        {
            Assert.Equal("0123456789#*", r.AllowedDigits);
            Assert.Equal("", r.EndKey);
            Assert.Equal(1, r.MinDigits);
            Assert.Equal(1, r.MaxDigits);
        });
    }

    [Fact]
    public async Task W6_Menu_StarKey_IsAccepted()
    {
        var json = """
            {
              "schemaVersion": 1,
              "name": "menu",
              "startStepId": "menu",
              "steps": [
                { "id": "menu", "type": "Menu",
                  "settings": { "prompt": "greeting.wav", "keys": [ "*" ] },
                  "next": { "*": "end", "timeout": "end", "invalid": "end" } },
                { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
              ]
            }
            """;
        var workflow = WorkflowParser.Parse(json);
        var channel = new FakeCallChannel().ReturnDigits("*");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal("*", result.Steps.Single(s => s.StepId == "menu").Outcome);
    }

    [Fact]
    public void W7_CollectDigits_RetryPromptAndEndKey_AreValidated()
    {
        var valid = WorkflowValidator.Validate(WorkflowParser.Parse(CollectWorkflow(
            "\"retryPrompt\": \"CodeRetry.wav\", \"maxAttempts\": 2, \"timeoutSeconds\": 5")));
        Assert.True(valid.IsValid, string.Join(" | ", valid.Errors));

        var badRetry = WorkflowValidator.Validate(WorkflowParser.Parse(CollectWorkflow(
            "\"retryPrompt\": \"\", \"maxAttempts\": 2, \"timeoutSeconds\": 5")));
        Assert.Contains(badRetry.Errors, e => e.StepId == "collect" && e.Message.Contains("retryPrompt"));

        var badEndKey = WorkflowValidator.Validate(WorkflowParser.Parse(
            CollectWorkflow("\"maxAttempts\": 1, \"timeoutSeconds\": 5").Replace("\"endKey\": \"#\"", "\"endKey\": \"Z\"")));
        Assert.Contains(badEndKey.Errors, e => e.StepId == "collect" && e.Message.Contains("endKey"));

        var starEndKey = WorkflowValidator.Validate(WorkflowParser.Parse(
            CollectWorkflow("\"maxAttempts\": 1, \"timeoutSeconds\": 5").Replace("\"endKey\": \"#\"", "\"endKey\": \"*\"")));
        Assert.True(starEndKey.IsValid, string.Join(" | ", starEndKey.Errors));

        var badMenuRetry = WorkflowValidator.Validate(WorkflowParser.Parse("""
            { "schemaVersion": 1, "name": "x", "startStepId": "menu", "steps": [
              { "id": "menu", "type": "Menu", "settings": { "prompt": "p", "retryPrompt": 5, "keys": [ "1" ] },
                "next": { "1": "end", "timeout": "end", "invalid": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """));
        Assert.Contains(badMenuRetry.Errors, e => e.StepId == "menu" && e.Message.Contains("retryPrompt"));
    }
}
