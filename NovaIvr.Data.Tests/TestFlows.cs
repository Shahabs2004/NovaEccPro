namespace NovaIvr.Data.Tests;

/// <summary>Workflow JSON for the tests. Audio names and numbers are invented.</summary>
internal static class TestFlows
{
    /// <summary>Two steps that are valid: a greeting, then a hang-up.</summary>
    public const string Valid = """
        {
          "schemaVersion": 1,
          "name": "Test flow",
          "startStepId": "greeting",
          "steps": [
            {
              "id": "greeting",
              "type": "PlayAudio",
              "settings": { "audio": "test-greeting" },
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

    /// <summary>The same flow with a different greeting, so two versions differ.</summary>
    public const string ValidSecondVersion = """
        {
          "schemaVersion": 1,
          "name": "Test flow",
          "startStepId": "greeting",
          "steps": [
            {
              "id": "greeting",
              "type": "PlayAudio",
              "settings": { "audio": "test-greeting-two" },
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

    /// <summary>A PlayAudio step without its audio setting: the validator reports an error.</summary>
    public const string Invalid = """
        {
          "schemaVersion": 1,
          "name": "Broken flow",
          "startStepId": "greeting",
          "steps": [
            {
              "id": "greeting",
              "type": "PlayAudio",
              "settings": {},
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

    public const string NotJson = "this is not a workflow";
}
