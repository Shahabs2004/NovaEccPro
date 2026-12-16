using NovaIvr.Workflow;

namespace NovaIvr.Workflow.Tests;

public sealed class Step6RecordMenuTests
{
    private static WorkflowInterpreter Interpreter() => new();

    private static string RecordWorkflow(string settings, string nextOutcomes = "\"success\": \"save\", \"silent\": \"end\", \"error\": \"end\"")
        => $$"""
            {
              "schemaVersion": 1,
              "name": "rec",
              "startStepId": "rec",
              "steps": [
                { "id": "rec", "type": "RecordVoice",
                  "settings": { "prompt": "p"{{settings}} },
                  "next": { {{nextOutcomes}} } },
                { "id": "save", "type": "SaveCallData", "settings": { "variables": [ "RecordingPath", "RecordingDuration", "RecordingAttempt" ] }, "next": { "success": "after" } },
                { "id": "after", "type": "PlayAudio", "settings": { "audio": "after-audio" }, "next": { "success": "end" } },
                { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
              ]
            }
            """;

    private static string MenuWorkflow(string keysJson, string settings = "", string nextOutcomes = null)
    {
        if (nextOutcomes == null)
        {
            nextOutcomes = "\"1\": \"save\", \"2\": \"save\", \"timeout\": \"end\", \"invalid\": \"end\"";
        }
        return $$"""
            {
              "schemaVersion": 1,
              "name": "menu",
              "startStepId": "menu",
              "steps": [
                { "id": "menu", "type": "Menu",
                  "settings": { "prompt": "p", "keys": {{keysJson}}{{settings}} },
                  "next": { {{nextOutcomes}} } },
                { "id": "save", "type": "SaveCallData", "settings": { "variables": [ "MenuSelection" ] }, "next": { "success": "after" } },
                { "id": "after", "type": "PlayAudio", "settings": { "audio": "after-audio" }, "next": { "success": "end" } },
                { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
              ]
            }
            """;
    }

    [Fact]
    public async Task V1_RecordVoice_HappyPath()
    {
        var workflow = WorkflowParser.Parse(RecordWorkflow(""));
        var channel = new FakeCallChannel().ReturnRecorded("rec.wav", 2.5);

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal("success", result.Steps.Single(s => s.StepId == "rec").Outcome);
        Assert.Contains("after", result.Steps.Select(s => s.StepId));
        Assert.Equal("rec.wav", result.CallData["RecordingPath"].AsText());
        Assert.Equal(2.5, result.CallData["RecordingDuration"].Number);
        Assert.Equal(1, result.CallData["RecordingAttempt"].Number);
        Assert.Single(channel.RecordRequests);
    }

    [Fact]
    public async Task V2_RecordVoice_RetryUsesRetryPrompt()
    {
        var workflow = WorkflowParser.Parse(RecordWorkflow(", \"retryPrompt\": \"retry-audio\", \"maxAttempts\": 2"));
        var channel = new FakeCallChannel().ReturnSilent().ReturnRecorded("r.wav", 1.0);

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal("success", result.Steps.Single(s => s.StepId == "rec").Outcome);
        Assert.Equal(2, result.CallData["RecordingAttempt"].Number);
        Assert.Equal(2, channel.RecordRequests.Count);
        Assert.Equal("p", channel.RecordRequests[0].Prompt);
        Assert.Equal("retry-audio", channel.RecordRequests[1].Prompt);
    }

    [Fact]
    public async Task V3_RecordVoice_AllSilent()
    {
        var workflow = WorkflowParser.Parse(RecordWorkflow(", \"maxAttempts\": 2"));
        var channel = new FakeCallChannel().ReturnSilent(2);

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal("silent", result.Steps.Single(s => s.StepId == "rec").Outcome);
        Assert.DoesNotContain("RecordingPath", result.CallData.Keys);
        Assert.Equal(2, channel.RecordRequests.Count);
    }

    [Fact]
    public async Task V4_RecordVoice_Failed()
    {
        var workflow = WorkflowParser.Parse(RecordWorkflow(""));
        var channel = new FakeCallChannel().ReturnFailed();

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal("error", result.Steps.Single(s => s.StepId == "rec").Outcome);
        Assert.Single(channel.RecordRequests);
    }

    [Fact]
    public async Task V5_RecordVoice_CallerHangsUp()
    {
        var workflow = WorkflowParser.Parse(RecordWorkflow(""));
        var channel = new FakeCallChannel().ReturnRecordingHangUp();

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.CallerHungUp, result.Status);
        Assert.DoesNotContain("after", result.Steps.Select(s => s.StepId));
    }

    [Fact]
    public async Task V6_RecordVoice_Defaults()
    {
        var workflow = WorkflowParser.Parse(RecordWorkflow(""));
        var channel = new FakeCallChannel().ReturnSilent();

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        var req = Assert.Single(channel.RecordRequests);
        Assert.Equal("p", req.Prompt);
        Assert.Equal(60, req.MaxSeconds);
        Assert.Equal(1, req.MinSeconds);
        Assert.Equal(3, req.SilenceTimeoutSeconds);
        Assert.Equal("#", req.EndKey);
    }

    [Fact]
    public void V7_RecordVoice_Validator()
    {
        // valid
        var validJson = """
            { "schemaVersion": 1, "name": "x", "startStepId": "rec", "steps": [
              { "id": "rec", "type": "RecordVoice", "settings": { "prompt": "p", "maxSeconds": 60, "minSeconds": 1, "silenceTimeoutSeconds": 3, "endKey": "#", "maxAttempts": 1 },
                "next": { "success": "end", "silent": "end", "error": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """;
        var valid = WorkflowValidator.Validate(WorkflowParser.Parse(validJson));
        Assert.True(valid.IsValid, string.Join(" | ", valid.Errors));

        // prompt required
        var noPrompt = """
            { "schemaVersion": 1, "name": "x", "startStepId": "rec", "steps": [
              { "id": "rec", "type": "RecordVoice", "settings": {}, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """;
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(noPrompt)).Errors.Any(e => e.StepId == "rec" && e.Message.Contains("prompt")));

        // maxSeconds >= 1
        var badMax = validJson.Replace("\"maxSeconds\": 60", "\"maxSeconds\": 0");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(badMax)).Errors.Any(e => e.StepId == "rec" && e.Message.Contains("maxSeconds")));

        // minSeconds >= 0 and <= maxSeconds
        var badMin = validJson.Replace("\"minSeconds\": 1", "\"minSeconds\": -1");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(badMin)).Errors.Any(e => e.StepId == "rec" && e.Message.Contains("minSeconds")));
        var badMinMax = validJson.Replace("\"minSeconds\": 1", "\"minSeconds\": 100").Replace("\"maxSeconds\": 60", "\"maxSeconds\": 10");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(badMinMax)).Errors.Any(e => e.StepId == "rec" && e.Message.Contains("minSeconds")));

        // silenceTimeoutSeconds >= 1
        var badSil = validJson.Replace("\"silenceTimeoutSeconds\": 3", "\"silenceTimeoutSeconds\": 0");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(badSil)).Errors.Any(e => e.StepId == "rec" && e.Message.Contains("silenceTimeoutSeconds")));

        // maxAttempts >= 1
        var badAtt = validJson.Replace("\"maxAttempts\": 1", "\"maxAttempts\": 0");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(badAtt)).Errors.Any(e => e.StepId == "rec" && e.Message.Contains("maxAttempts")));

        // endKey invalid
        var badKey = validJson.Replace("\"endKey\": \"#\"", "\"endKey\": \"Z\"");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(badKey)).Errors.Any(e => e.StepId == "rec" && e.Message.Contains("endKey")));
    }

    [Fact]
    public async Task M1_Menu_Keys()
    {
        // key 1
        {
            var json = MenuWorkflow("[\"1\",\"2\"]", ", \"output\": \"MenuSelection\"");
            var workflow = WorkflowParser.Parse(json);
            var channel = new FakeCallChannel().ReturnDigits("1");
            var result = await Interpreter().RunAsync(workflow, channel);
            Assert.Equal(WorkflowRunStatus.Completed, result.Status);
            Assert.Equal("1", result.Steps.Single(s => s.StepId == "menu").Outcome);
            Assert.Equal("1", result.CallData["MenuSelection"].AsText());
        }
        // key 2
        {
            var json = MenuWorkflow("[\"1\",\"2\"]", ", \"output\": \"MenuSelection\"");
            var workflow = WorkflowParser.Parse(json);
            var channel = new FakeCallChannel().ReturnDigits("2");
            var result = await Interpreter().RunAsync(workflow, channel);
            Assert.Equal(WorkflowRunStatus.Completed, result.Status);
            Assert.Equal("2", result.Steps.Single(s => s.StepId == "menu").Outcome);
            Assert.Equal("2", result.CallData["MenuSelection"].AsText());
        }
    }

    [Fact]
    public async Task M2_Menu_InvalidThenValid()
    {
        var json = MenuWorkflow("[\"1\",\"2\"]", ", \"maxAttempts\": 2");
        var workflow = WorkflowParser.Parse(json);
        var channel = new FakeCallChannel().ReturnDigits("9", "1");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal("1", result.Steps.Single(s => s.StepId == "menu").Outcome);
        Assert.Equal("1", result.CallData["MenuSelection"].AsText());
        Assert.Equal(2, channel.CollectRequests.Count);
    }

    [Fact]
    public async Task M3_Menu_TimeoutAndInvalid()
    {
        // timeout last
        {
            var json = MenuWorkflow("[\"1\",\"2\"]", ", \"maxAttempts\": 1");
            var workflow = WorkflowParser.Parse(json);
            var channel = new FakeCallChannel().ReturnTimeouts(1);
            var result = await Interpreter().RunAsync(workflow, channel);
            Assert.Equal(WorkflowRunStatus.Completed, result.Status);
            Assert.Equal("timeout", result.Steps.Single(s => s.StepId == "menu").Outcome);
        }
        // invalid last
        {
            var json = MenuWorkflow("[\"1\",\"2\"]", ", \"maxAttempts\": 1");
            var workflow = WorkflowParser.Parse(json);
            var channel = new FakeCallChannel().ReturnDigits("9");
            var result = await Interpreter().RunAsync(workflow, channel);
            Assert.Equal(WorkflowRunStatus.Completed, result.Status);
            Assert.Equal("invalid", result.Steps.Single(s => s.StepId == "menu").Outcome);
        }
    }

    [Fact]
    public async Task M4_Menu_CallerHangsUp()
    {
        var json = MenuWorkflow("[\"1\",\"2\"]", ", \"maxAttempts\": 1");
        var workflow = WorkflowParser.Parse(json);
        var channel = new FakeCallChannel().ReturnHangUp();

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.CallerHungUp, result.Status);
    }

    [Fact]
    public async Task M5_Menu_CustomOutput()
    {
        var json = MenuWorkflow("[\"1\",\"2\"]", ", \"output\": \"Choice\"");
        // adjust save variables
        json = json.Replace("\"variables\": [ \"MenuSelection\" ]", "\"variables\": [ \"Choice\" ]");
        var workflow = WorkflowParser.Parse(json);
        var channel = new FakeCallChannel().ReturnDigits("2");

        var result = await Interpreter().RunAsync(workflow, channel);

        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal("2", result.CallData["Choice"].AsText());
        Assert.False(result.CallData.ContainsKey("MenuSelection"));
    }

    [Fact]
    public void M6_Menu_Validator()
    {
        var validJson = """
            { "schemaVersion": 1, "name": "x", "startStepId": "menu", "steps": [
              { "id": "menu", "type": "Menu", "settings": { "prompt": "p", "keys": [ "1", "2" ], "timeoutSeconds": 5, "maxAttempts": 1, "output": "Choice" },
                "next": { "1": "end", "2": "end", "timeout": "end", "invalid": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """;
        var valid = WorkflowValidator.Validate(WorkflowParser.Parse(validJson));
        Assert.True(valid.IsValid, string.Join(" | ", valid.Errors));

        // empty keys
        var emptyKeys = validJson.Replace("\"keys\": [ \"1\", \"2\" ]", "\"keys\": [ ]");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(emptyKeys)).Errors.Any(e => e.StepId == "menu" && e.Message.Contains("keys")));

        // duplicate keys
        var dup = validJson.Replace("\"keys\": [ \"1\", \"2\" ]", "\"keys\": [ \"1\", \"1\" ]");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(dup)).Errors.Any(e => e.StepId == "menu" && e.Message.Contains("duplicate")));

        // multi-char key
        var multi = validJson.Replace("\"keys\": [ \"1\", \"2\" ]", "\"keys\": [ \"12\" ]");
        var multiNext = multi.Replace("\"1\": \"end\", \"2\": \"end\"", "\"12\": \"end\"");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(multiNext)).Errors.Any(e => e.StepId == "menu" && e.Message.Contains("key")));

        // timeoutSeconds 0
        var badTo = validJson.Replace("\"timeoutSeconds\": 5", "\"timeoutSeconds\": 0");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(badTo)).Errors.Any(e => e.StepId == "menu" && e.Message.Contains("timeoutSeconds")));

        // maxAttempts 0
        var badAtt = validJson.Replace("\"maxAttempts\": 1", "\"maxAttempts\": 0");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(badAtt)).Errors.Any(e => e.StepId == "menu" && e.Message.Contains("maxAttempts")));

        // missing next step for a key
        var missingNext = validJson.Replace("\"1\": \"end\", \"2\": \"end\", \"timeout\": \"end\", \"invalid\": \"end\"", "\"2\": \"end\", \"timeout\": \"end\", \"invalid\": \"end\"");
        Assert.True(WorkflowValidator.Validate(WorkflowParser.Parse(missingNext)).Errors.Any(e => e.StepId == "menu" && e.Message.Contains("next step")));
    }

    [Fact]
    public void M7_Parser_RoundTrip()
    {
        var json = """
            {
              "schemaVersion": 1,
              "name": "both",
              "startStepId": "rec",
              "steps": [
                { "id": "rec", "type": "RecordVoice", "settings": { "prompt": "p" }, "next": { "success": "menu", "silent": "menu", "error": "end" } },
                { "id": "menu", "type": "Menu", "settings": { "prompt": "p", "keys": [ "1" ] }, "next": { "1": "end", "timeout": "end", "invalid": "end" } },
                { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
              ]
            }
            """;
        var parsed = WorkflowParser.Parse(json);
        Assert.Contains(parsed.Steps, s => s.Type == WorkflowStepTypes.RecordVoice);
        Assert.Contains(parsed.Steps, s => s.Type == WorkflowStepTypes.Menu);

        // round trip: re-serialize and parse
        var opts = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
        var reJson = System.Text.Json.JsonSerializer.Serialize(parsed, opts);
        var reparsed = WorkflowParser.Parse(reJson);
        Assert.Equal(parsed.Steps.Count, reparsed.Steps.Count);

        // unknown type still refused
        var ex = Assert.Throws<WorkflowParseException>(() => WorkflowParser.Parse("""
            { "schemaVersion": 1, "name": "x", "startStepId": "a", "steps": [
              { "id": "a", "type": "TotallyUnknown", "settings": {}, "next": {} } ] }
            """));
        Assert.Contains("unknown type", ex.Message);
    }
}
