using System.Text.Json;

namespace NovaIvr.Workflow;

/// <summary>The step types this version of the workflow core understands.</summary>
public static class WorkflowStepTypes
{
    public const string PlayAudio = "PlayAudio";
    public const string CollectDigits = "CollectDigits";
    public const string RecordVoice = "RecordVoice";
    public const string Menu = "Menu";
    public const string CheckBlacklist = "CheckBlacklist";
    public const string SetVariable = "SetVariable";
    public const string Compare = "Compare";
    public const string SaveCallData = "SaveCallData";
    public const string HangUp = "HangUp";

    public static readonly IReadOnlyList<string> Known = new[]
    {
        PlayAudio, CollectDigits, RecordVoice, Menu, CheckBlacklist, SetVariable, Compare, SaveCallData, HangUp,
    };

    public static bool IsKnown(string? type)
        => type != null && Known.Contains(type, StringComparer.Ordinal);
}

/// <summary>One step of a workflow. Settings are the step's JSON settings, unread.</summary>
public sealed class WorkflowStep
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public Dictionary<string, JsonElement> Settings { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Outcome name to the next step id. A missing outcome ends the workflow.</summary>
    public Dictionary<string, string> Next { get; set; } = new(StringComparer.Ordinal);

    public bool TryGetSetting(string name, out JsonElement value)
    {
        value = default;
        return Settings.TryGetValue(name, out value) && value.ValueKind != JsonValueKind.Undefined;
    }

    public string? GetText(string name)
        => TryGetSetting(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public int? GetInt(string name)
    {
        if (!TryGetSetting(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        return value.TryGetInt32(out var number) ? number : null;
    }

    public bool? GetBool(string name)
        => TryGetSetting(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    public IReadOnlyList<string>? GetTextList(string name)
    {
        if (!TryGetSetting(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var list = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            list.Add(item.GetString() ?? "");
        }

        return list;
    }
}

/// <summary>A workflow definition: a name, a start step and a list of steps.</summary>
public sealed class WorkflowDefinition
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string Name { get; set; } = "";
    public string StartStepId { get; set; } = "";
    public List<WorkflowStep> Steps { get; set; } = new();

    public WorkflowStep? FindStep(string? id)
        => id == null ? null : Steps.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
}
