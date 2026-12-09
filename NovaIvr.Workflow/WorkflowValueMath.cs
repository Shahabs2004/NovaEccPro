namespace NovaIvr.Workflow;

/// <summary>Compares two workflow values. Numbers are compared as numbers, even in text.</summary>
public static class WorkflowValueMath
{
    public static bool AreEqual(WorkflowValue? left, WorkflowValue? right)
    {
        if (left == null || right == null)
        {
            return IsEmpty(left) && IsEmpty(right);
        }

        if (left.TryGetNumber(out var leftNumber) && right.TryGetNumber(out var rightNumber))
        {
            return leftNumber.Equals(rightNumber);
        }

        return string.Equals(left.AsText(), right.AsText(), StringComparison.Ordinal);
    }

    /// <summary>Returns less than 0, 0 or greater than 0. Numbers first, then text.</summary>
    public static int Compare(WorkflowValue? left, WorkflowValue? right)
    {
        if (left == null && right == null)
        {
            return 0;
        }

        if (left == null)
        {
            return -1;
        }

        if (right == null)
        {
            return 1;
        }

        if (left.TryGetNumber(out var leftNumber) && right.TryGetNumber(out var rightNumber))
        {
            return leftNumber.CompareTo(rightNumber);
        }

        return string.CompareOrdinal(left.AsText(), right.AsText());
    }

    public static bool IsEmpty(WorkflowValue? value)
        => value == null || value.AsText().Length == 0;
}
