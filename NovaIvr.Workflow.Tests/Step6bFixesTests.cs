using NovaIvr.Workflow;

namespace NovaIvr.Workflow.Tests;

public sealed class Step6bFixesTests
{
    [Fact]
    public void F1_MenuNonAsciiKeysRefused()
    {
        // Persian digit key is refused.
        var persian = "{ \"schemaVersion\": 1, \"name\": \"x\", \"startStepId\": \"menu\", \"steps\": [ " +
            "{ \"id\": \"menu\", \"type\": \"Menu\", \"settings\": { \"prompt\": \"p\", \"keys\": [ \"\u06F1\" ] }, " +
            "\"next\": { \"\u06F1\": \"end\", \"timeout\": \"end\", \"invalid\": \"end\" } }, " +
            "{ \"id\": \"end\", \"type\": \"HangUp\", \"settings\": {}, \"next\": {} } ] }";
        var persianErrors = WorkflowValidator.Validate(WorkflowParser.Parse(persian)).Errors;
        Assert.Contains(persianErrors, e => e.StepId == "menu" && e.Message.Contains("key") && e.Message.Contains("not allowed"));

        // Arabic-Indic digit key is refused.
        var arabic = persian.Replace("\u06F1", "\u0661");
        var arabicErrors = WorkflowValidator.Validate(WorkflowParser.Parse(arabic)).Errors;
        Assert.Contains(arabicErrors, e => e.StepId == "menu" && e.Message.Contains("key") && e.Message.Contains("not allowed"));

        // ASCII 1, # and * are accepted.
        foreach (var k in new[] { "1", "#", "*" })
        {
            var json = "{ \"schemaVersion\": 1, \"name\": \"x\", \"startStepId\": \"menu\", \"steps\": [ " +
                "{ \"id\": \"menu\", \"type\": \"Menu\", \"settings\": { \"prompt\": \"p\", \"keys\": [ \"" + k + "\" ] }, " +
                "\"next\": { \"" + k + "\": \"end\", \"timeout\": \"end\", \"invalid\": \"end\" } }, " +
                "{ \"id\": \"end\", \"type\": \"HangUp\", \"settings\": {}, \"next\": {} } ] }";
            var valid = WorkflowValidator.Validate(WorkflowParser.Parse(json));
            Assert.True(valid.IsValid, string.Join(" | ", valid.Errors));
        }
    }

    [Fact]
    public void F2_RecordVoiceEndKeyAsciiOnly()
    {
        var validJson = """
            { "schemaVersion": 1, "name": "x", "startStepId": "rec", "steps": [
              { "id": "rec", "type": "RecordVoice", "settings": { "prompt": "p", "maxSeconds": 60, "minSeconds": 1, "silenceTimeoutSeconds": 3, "endKey": "#", "maxAttempts": 1 },
                "next": { "success": "end", "silent": "end", "error": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """;

        // Persian digit endKey is refused.
        var badPersian = validJson.Replace("\"endKey\": \"#\"", "\"endKey\": \"\u06F1\"");
        var badErrors = WorkflowValidator.Validate(WorkflowParser.Parse(badPersian)).Errors;
        Assert.Contains(badErrors, e => e.StepId == "rec" && e.Message.Contains("endKey"));

        // Accepted: #, *, 5, empty.
        foreach (var ek in new[] { "#", "*", "5", "" })
        {
            var json = validJson.Replace("\"endKey\": \"#\"", "\"endKey\": \"" + ek + "\"");
            var v = WorkflowValidator.Validate(WorkflowParser.Parse(json));
            Assert.True(v.IsValid, string.Join(" | ", v.Errors));
        }
    }

    [Fact]
    public void F3_RecordVoiceMinMaxEffective()
    {
        // only minSeconds 90 (no maxSeconds): refused because > default max 60.
        var onlyMin90 = """
            { "schemaVersion": 1, "name": "x", "startStepId": "rec", "steps": [
              { "id": "rec", "type": "RecordVoice", "settings": { "prompt": "p", "minSeconds": 90 },
                "next": { "success": "end", "silent": "end", "error": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """;
        var e90 = WorkflowValidator.Validate(WorkflowParser.Parse(onlyMin90)).Errors;
        Assert.Contains(e90, e => e.StepId == "rec" && e.Message.Contains("minSeconds"));

        // only minSeconds 30: accepted.
        var onlyMin30 = onlyMin90.Replace("\"minSeconds\": 90", "\"minSeconds\": 30");
        var v30 = WorkflowValidator.Validate(WorkflowParser.Parse(onlyMin30));
        Assert.True(v30.IsValid, string.Join(" | ", v30.Errors));

        // only maxSeconds 10 (default minSeconds 1): accepted.
        var onlyMax10 = """
            { "schemaVersion": 1, "name": "x", "startStepId": "rec", "steps": [
              { "id": "rec", "type": "RecordVoice", "settings": { "prompt": "p", "maxSeconds": 10 },
                "next": { "success": "end", "silent": "end", "error": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """;
        var vMax10 = WorkflowValidator.Validate(WorkflowParser.Parse(onlyMax10));
        Assert.True(vMax10.IsValid, string.Join(" | ", vMax10.Errors));

        // maxSeconds 1 and minSeconds 5: refused.
        var both = """
            { "schemaVersion": 1, "name": "x", "startStepId": "rec", "steps": [
              { "id": "rec", "type": "RecordVoice", "settings": { "prompt": "p", "maxSeconds": 1, "minSeconds": 5 },
                "next": { "success": "end", "silent": "end", "error": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """;
        var bothErrors = WorkflowValidator.Validate(WorkflowParser.Parse(both)).Errors;
        Assert.Contains(bothErrors, e => e.StepId == "rec" && e.Message.Contains("minSeconds"));
    }
}
