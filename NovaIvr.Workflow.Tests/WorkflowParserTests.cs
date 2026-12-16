using NovaIvr.Workflow;

namespace NovaIvr.Workflow.Tests;

public sealed class WorkflowParserTests
{
    [Fact]
    public void TheDefaultFlow_ParsesWithItsSettingsAndOutcomes()
    {
        var workflow = WorkflowParser.Parse(TestWorkflows.DefaultFlow);

        Assert.Equal(1, workflow.SchemaVersion);
        Assert.Equal("Default example", workflow.Name);
        Assert.Equal("check-blacklist", workflow.StartStepId);
        Assert.Equal(10, workflow.Steps.Count);

        var collect = Assert.Single(workflow.Steps, s => s.Id == "collect-code");
        Assert.Equal(WorkflowStepTypes.CollectDigits, collect.Type);
        Assert.Equal(4, collect.GetInt("minDigits"));
        Assert.Equal(8, collect.GetInt("maxDigits"));
        Assert.Equal("#", collect.GetText("endKey"));
        Assert.Equal("CallerCode", collect.GetText("output"));
        Assert.Equal(3, collect.Next.Count);
        Assert.Equal("no-code", collect.Next["timeout"]);
    }

    [Fact]
    public void TheDefaultFlow_HasNoValidationErrors()
    {
        var result = WorkflowValidator.Validate(TestWorkflows.Default());

        Assert.True(result.IsValid, string.Join(" | ", result.Errors));
    }

    [Fact]
    public void BadJson_GivesAClearError()
    {
        var error = Assert.Throws<WorkflowParseException>(() => WorkflowParser.Parse("{ \"schemaVersion\": 1, "));

        Assert.Contains("not valid", error.Message);
    }

    [Fact]
    public void EmptyJson_GivesAClearError()
    {
        var error = Assert.Throws<WorkflowParseException>(() => WorkflowParser.Parse("   "));

        Assert.Contains("empty", error.Message);
    }

    [Fact]
    public void AnUnknownStepType_GivesAClearError()
    {
        var error = Assert.Throws<WorkflowParseException>(() => WorkflowParser.Parse("""
            { "schemaVersion": 1, "name": "x", "startStepId": "a", "steps": [
              { "id": "a", "type": "DefinitelyUnknown", "settings": {}, "next": {} } ] }
            """));

        Assert.Contains("DefinitelyUnknown", error.Message);
        Assert.Contains("unknown type", error.Message);
    }

    [Fact]
    public void AWrongSchemaVersion_GivesAClearError()
    {
        var error = Assert.Throws<WorkflowParseException>(() => WorkflowParser.Parse("""
            { "schemaVersion": 2, "name": "x", "startStepId": "a", "steps": [
              { "id": "a", "type": "HangUp", "settings": {}, "next": {} } ] }
            """));

        Assert.Contains("schemaVersion 2", error.Message);
        Assert.Contains("not supported", error.Message);
    }

    [Fact]
    public void AMissingSchemaVersion_GivesAClearError()
    {
        var error = Assert.Throws<WorkflowParseException>(() => WorkflowParser.Parse("""
            { "name": "x", "startStepId": "a", "steps": [] }
            """));

        Assert.Contains("schemaVersion", error.Message);
    }

    [Fact]
    public void AStepWithoutAnId_GivesAClearError()
    {
        var error = Assert.Throws<WorkflowParseException>(() => WorkflowParser.Parse("""
            { "schemaVersion": 1, "name": "x", "startStepId": "a", "steps": [
              { "type": "HangUp", "settings": {}, "next": {} } ] }
            """));

        Assert.Contains("no id", error.Message);
    }
}
