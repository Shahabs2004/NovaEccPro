using System.Text.Json;

namespace NovaIvr.Workflow;

/// <summary>The type of a workflow variable.</summary>
public enum WorkflowValueType
{
    Text,
    Number,
    Boolean,
}

/// <summary>A typed value of one run. Nothing here is shared between runs.</summary>
public sealed class WorkflowValue : IEquatable<WorkflowValue>
{
    private WorkflowValue(WorkflowValueType type, string text, double number, bool boolean)
    {
        Type = type;
        Text = text;
        Number = number;
        Boolean = boolean;
    }

    public WorkflowValueType Type { get; }

    public string Text { get; }

    public double Number { get; }

    public bool Boolean { get; }

    public static WorkflowValue FromText(string text) => new(WorkflowValueType.Text, text, 0, false);

    public static WorkflowValue FromNumber(double number)
        => new(WorkflowValueType.Number, "", number, false);

    public static WorkflowValue FromBoolean(bool value)
        => new(WorkflowValueType.Boolean, "", 0, value);

    /// <summary>Reads a JSON value as a typed workflow value. Text stays text.</summary>
    public static WorkflowValue FromJson(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Number => FromNumber(element.GetDouble()),
            JsonValueKind.True => FromBoolean(true),
            JsonValueKind.False => FromBoolean(false),
            JsonValueKind.String => FromText(element.GetString() ?? ""),
            _ => FromText(element.ToString()),
        };
    }

    public string AsText()
    {
        return Type switch
        {
            WorkflowValueType.Number => Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            WorkflowValueType.Boolean => Boolean ? "true" : "false",
            _ => Text,
        };
    }

    public bool TryGetNumber(out double number)
    {
        if (Type == WorkflowValueType.Number)
        {
            number = Number;
            return true;
        }

        return double.TryParse(
            AsText(),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out number);
    }

    public bool Equals(WorkflowValue? other) => WorkflowValueMath.AreEqual(this, other);

    public override bool Equals(object? obj) => obj is WorkflowValue other && Equals(other);

    public override int GetHashCode() => AsText().GetHashCode(StringComparison.Ordinal);

    public override string ToString() => AsText();
}
