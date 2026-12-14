using NovaIvr.Workflow;

namespace NovaIvr.Workflow.Tests;

public sealed class WorkflowValidatorTests
{
    private static WorkflowValidationResult Validate(string json)
        => WorkflowValidator.Validate(WorkflowParser.Parse(json));

    private static bool HasError(WorkflowValidationResult result, string stepId, string text)
        => result.Errors.Any(e => e.StepId == stepId && e.Message.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void TheDefaultFlow_HasNoErrorsAndNoWarnings()
    {
        var result = Validate(TestWorkflows.DefaultFlow);

        Assert.True(result.IsValid, string.Join(" | ", result.Errors));
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void MissingStartStep_IsAnError()
    {
        var result = Validate("""
            { "schemaVersion": 1, "name": "x", "startStepId": "", "steps": [
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);

        Assert.False(result.IsValid);
        Assert.True(HasError(result, "", "has no start step"));
    }

    [Fact]
    public void StartStepThatDoesNotExist_IsAnError()
    {
        var result = Validate("""
            { "schemaVersion": 1, "name": "x", "startStepId": "nope", "steps": [
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);

        Assert.True(HasError(result, "nope", "does not exist"));
    }

    [Fact]
    public void DuplicateStepIds_IsAnError()
    {
        var result = Validate("""
            { "schemaVersion": 1, "name": "x", "startStepId": "end", "steps": [
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);

        Assert.True(HasError(result, "end", "used more than once"));
    }

    [Fact]
    public void AnOutcomeThatPointsToAMissingStep_IsAnError()
    {
        var result = Validate("""
            { "schemaVersion": 1, "name": "x", "startStepId": "a", "steps": [
              { "id": "a", "type": "PlayAudio", "settings": { "audio": "hi" }, "next": { "success": "gone" } } ] }
            """);

        Assert.True(HasError(result, "a", "does not exist"));
    }

    [Fact]
    public void AnUnknownStepType_IsAnError()
    {
        var workflow = new WorkflowDefinition
        {
            StartStepId = "a",
            Steps =
            {
                new WorkflowStep { Id = "a", Type = "DefinitelyUnknown", Next = { ["success"] = "end" } },
                new WorkflowStep { Id = "end", Type = WorkflowStepTypes.HangUp },
            },
        };

        var result = WorkflowValidator.Validate(workflow);

        Assert.True(HasError(result, "a", "unknown type"));
    }

    [Fact]
    public void AMissingRequiredSetting_IsAnError()
    {
        var result = Validate("""
            { "schemaVersion": 1, "name": "x", "startStepId": "a", "steps": [
              { "id": "a", "type": "PlayAudio", "settings": {}, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);

        Assert.True(HasError(result, "a", "audio"));
    }

    [Fact]
    public void MinDigitsGreaterThanMaxDigits_IsAnError()
    {
        var result = Validate(CollectFlow("""
            "minDigits": 8, "maxDigits": 4
            """));

        Assert.True(HasError(result, "collect", "minDigits"));
    }

    [Fact]
    public void MaxAttemptsBelowOne_IsAnError()
    {
        var result = Validate(CollectFlow("""
            "minDigits": 1, "maxDigits": 4, "maxAttempts": 0
            """));

        Assert.True(HasError(result, "collect", "maxAttempts"));
    }

    [Fact]
    public void TimeoutBelowOne_IsAnError()
    {
        var result = Validate(CollectFlow("""
            "minDigits": 1, "maxDigits": 4, "timeoutSeconds": 0
            """));

        Assert.True(HasError(result, "collect", "timeoutSeconds"));
    }

    [Fact]
    public void AStepThatCannotBeReached_IsAnError()
    {
        var result = Validate("""
            { "schemaVersion": 1, "name": "x", "startStepId": "a", "steps": [
              { "id": "a", "type": "CheckBlacklist", "settings": {}, "next": { "allowed": "end", "blocked": "end" } },
              { "id": "lost", "type": "HangUp", "settings": {}, "next": {} },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);

        Assert.True(HasError(result, "lost", "cannot be reached"));
    }

    [Fact]
    public void ACycle_IsAnError()
    {
        var result = Validate("""
            { "schemaVersion": 1, "name": "x", "startStepId": "a", "steps": [
              { "id": "a", "type": "CheckBlacklist", "settings": {}, "next": { "allowed": "b", "blocked": "b" } },
              { "id": "b", "type": "CheckBlacklist", "settings": {}, "next": { "allowed": "a", "blocked": "a" } } ] }
            """);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("cycle", StringComparison.Ordinal));
    }

    [Fact]
    public void APathThatDoesNotEndInHangUp_IsAnError()
    {
        var result = Validate("""
            { "schemaVersion": 1, "name": "x", "startStepId": "a", "steps": [
              { "id": "a", "type": "PlayAudio", "settings": { "audio": "hi" }, "next": {} } ] }
            """);

        Assert.True(HasError(result, "a", "does not end in HangUp"));
    }

    [Fact]
    public void AVariableThatNoStepSets_IsAnError()
    {
        var result = Validate("""
            { "schemaVersion": 1, "name": "x", "startStepId": "cmp", "steps": [
              { "id": "cmp", "type": "Compare", "settings": { "variable": "NobodySetsThis", "operator": "isEmpty" },
                "next": { "true": "end", "false": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);

        Assert.True(HasError(result, "cmp", "no step sets it"));
    }

    [Fact]
    public void AWorkflowWithoutCheckBlacklist_GivesAWarning()
    {
        var result = Validate("""
            { "schemaVersion": 1, "name": "x", "startStepId": "a", "steps": [
              { "id": "a", "type": "PlayAudio", "settings": { "audio": "hi" }, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Message.Contains("CheckBlacklist", StringComparison.Ordinal));
    }

    private static string CollectFlow(string settings)
        => $$"""
            { "schemaVersion": 1, "name": "x", "startStepId": "collect", "steps": [
              { "id": "collect", "type": "CollectDigits",
                "settings": { "prompt": "p", "endKey": "#", "output": "CallerCode", {{settings}} },
                "next": { "success": "end", "timeout": "end", "invalid": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """;
}
