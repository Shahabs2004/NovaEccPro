namespace NovaIvr.Workflow.Tests;

/// <summary>Workflow JSON used by the tests. Audio names and numbers are invented.</summary>
internal static class TestWorkflows
{
    /// <summary>The default example flow of requirements section 9, as far as this step supports it.</summary>
    public const string DefaultFlow = """
        {
          "schemaVersion": 1,
          "name": "Default example",
          "startStepId": "check-blacklist",
          "steps": [
            {
              "id": "check-blacklist",
              "type": "CheckBlacklist",
              "settings": {},
              "next": { "blocked": "blocked-announce", "allowed": "greeting" }
            },
            {
              "id": "blocked-announce",
              "type": "PlayAudio",
              "settings": { "audio": "blocked-announcement" },
              "next": { "success": "blocked-hangup" }
            },
            {
              "id": "blocked-hangup",
              "type": "HangUp",
              "settings": {},
              "next": {}
            },
            {
              "id": "greeting",
              "type": "PlayAudio",
              "settings": { "audio": "greeting" },
              "next": { "success": "collect-code" }
            },
            {
              "id": "collect-code",
              "type": "CollectDigits",
              "settings": {
                "prompt": "enter-code",
                "minDigits": 4,
                "maxDigits": 8,
                "endKey": "#",
                "timeoutSeconds": 5,
                "maxAttempts": 3,
                "output": "CallerCode"
              },
              "next": { "success": "describe-problem", "timeout": "no-code", "invalid": "no-code" }
            },
            {
              "id": "no-code",
              "type": "PlayAudio",
              "settings": { "audio": "continue-without-code" },
              "next": { "success": "save-call-data" }
            },
            {
              "id": "describe-problem",
              "type": "PlayAudio",
              "settings": { "audio": "describe-problem" },
              "next": { "success": "save-call-data" }
            },
            {
              "id": "save-call-data",
              "type": "SaveCallData",
              "settings": { "variables": [ "CallerCode", "CallId" ] },
              "next": { "success": "goodbye" }
            },
            {
              "id": "goodbye",
              "type": "PlayAudio",
              "settings": { "audio": "goodbye" },
              "next": { "success": "hangup" }
            },
            {
              "id": "hangup",
              "type": "HangUp",
              "settings": {},
              "next": {}
            }
          ]
        }
        """;

    public static WorkflowDefinition Default() => WorkflowParser.Parse(DefaultFlow);

    /// <summary>SetVariable then Compare, with a yes and a no branch that both end in HangUp.</summary>
    public static WorkflowDefinition CompareFlow(string setValue, string setType, string operatorName, string? compareValueJson)
    {
        var valueSetting = compareValueJson == null ? "" : $", \"value\": {compareValueJson}";
        var json = $$"""
            {
              "schemaVersion": 1,
              "name": "Compare flow",
              "startStepId": "set",
              "steps": [
                {
                  "id": "set",
                  "type": "SetVariable",
                  "settings": { "name": "code", "type": "{{setType}}", "value": {{System.Text.Json.JsonSerializer.Serialize(setValue)}} },
                  "next": { "success": "cmp" }
                },
                {
                  "id": "cmp",
                  "type": "Compare",
                  "settings": { "variable": "code", "operator": "{{operatorName}}"{{valueSetting}} },
                  "next": { "true": "yes", "false": "no" }
                },
                {
                  "id": "yes",
                  "type": "PlayAudio",
                  "settings": { "audio": "yes-audio" },
                  "next": { "success": "end" }
                },
                {
                  "id": "no",
                  "type": "PlayAudio",
                  "settings": { "audio": "no-audio" },
                  "next": { "success": "end" }
                },
                {
                  "id": "end",
                  "type": "HangUp",
                  "settings": {},
                  "next": {}
                }
              ]
            }
            """;

        return WorkflowParser.Parse(json);
    }

    /// <summary>CollectDigits into CallerCode, save it, then hang up.</summary>
    public const string CollectAndSave = """
        {
          "schemaVersion": 1,
          "name": "Collect and save",
          "startStepId": "collect",
          "steps": [
            {
              "id": "collect",
              "type": "CollectDigits",
              "settings": {
                "prompt": "enter-code",
                "minDigits": 1,
                "maxDigits": 8,
                "endKey": "#",
                "timeoutSeconds": 5,
                "maxAttempts": 1,
                "output": "CallerCode"
              },
              "next": { "success": "save", "timeout": "save", "invalid": "save" }
            },
            {
              "id": "save",
              "type": "SaveCallData",
              "settings": { "variables": [ "CallerCode" ] },
              "next": { "success": "after" }
            },
            {
              "id": "after",
              "type": "PlayAudio",
              "settings": { "audio": "after-audio" },
              "next": { "success": "end" }
            },
            {
              "id": "end",
              "type": "HangUp",
              "settings": {},
              "next": {}
            }
          ]
        }
        """;
}
