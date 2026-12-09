using System.Text.Json;

namespace NovaIvr.Workflow;

/// <summary>The workflow JSON cannot be read. The message says what is wrong and where.</summary>
public sealed class WorkflowParseException : Exception
{
    public WorkflowParseException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>Reads workflow JSON into a definition. It does not check the graph; the validator does that.</summary>
public static class WorkflowParser
{
    public static WorkflowDefinition Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new WorkflowParseException("The workflow JSON is empty.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new WorkflowParseException($"The workflow JSON is not valid: {ex.Message}", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new WorkflowParseException("The workflow JSON must be an object.");
            }

            var definition = new WorkflowDefinition
            {
                SchemaVersion = ReadSchemaVersion(root),
                Name = ReadOptionalText(root, "name") ?? "",
                StartStepId = ReadOptionalText(root, "startStepId") ?? "",
            };

            if (!root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
            {
                throw new WorkflowParseException("The workflow JSON needs a 'steps' array.");
            }

            var index = 0;
            foreach (var element in steps.EnumerateArray())
            {
                definition.Steps.Add(ReadStep(element, index));
                index++;
            }

            return definition;
        }
    }

    private static int ReadSchemaVersion(JsonElement root)
    {
        if (!root.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out var number))
        {
            throw new WorkflowParseException(
                $"schemaVersion is missing or not a number. This program supports schemaVersion {WorkflowDefinition.CurrentSchemaVersion}.");
        }

        if (number != WorkflowDefinition.CurrentSchemaVersion)
        {
            throw new WorkflowParseException(
                $"schemaVersion {number} is not supported. This program supports schemaVersion {WorkflowDefinition.CurrentSchemaVersion}.");
        }

        return number;
    }

    private static WorkflowStep ReadStep(JsonElement element, int index)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new WorkflowParseException($"Step {index + 1} is not an object.");
        }

        var id = ReadOptionalText(element, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new WorkflowParseException($"Step {index + 1} has no id.");
        }

        var type = ReadOptionalText(element, "type");
        if (string.IsNullOrWhiteSpace(type))
        {
            throw new WorkflowParseException($"Step '{id}' has no type.");
        }

        if (!WorkflowStepTypes.IsKnown(type))
        {
            throw new WorkflowParseException(
                $"Step '{id}' has the unknown type '{type}'. Known types: {string.Join(", ", WorkflowStepTypes.Known)}.");
        }

        var step = new WorkflowStep { Id = id, Type = type };

        if (element.TryGetProperty("settings", out var settings) && settings.ValueKind != JsonValueKind.Null)
        {
            if (settings.ValueKind != JsonValueKind.Object)
            {
                throw new WorkflowParseException($"Step '{id}' has settings that are not an object.");
            }

            foreach (var setting in settings.EnumerateObject())
            {
                step.Settings[setting.Name] = setting.Value.Clone();
            }
        }

        if (element.TryGetProperty("next", out var next) && next.ValueKind != JsonValueKind.Null)
        {
            if (next.ValueKind != JsonValueKind.Object)
            {
                throw new WorkflowParseException($"Step '{id}' has a 'next' that is not an object.");
            }

            foreach (var outcome in next.EnumerateObject())
            {
                if (outcome.Value.ValueKind != JsonValueKind.String)
                {
                    throw new WorkflowParseException(
                        $"Step '{id}' sends the outcome '{outcome.Name}' to a value that is not a step id.");
                }

                step.Next[outcome.Name] = outcome.Value.GetString() ?? "";
            }
        }

        return step;
    }

    private static string? ReadOptionalText(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }
}
