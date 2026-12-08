namespace NovaCdr.Core.Data;

/// <summary>Who wrote a directory row. A write never replaces a row written by a higher source.</summary>
public enum ExtensionSource : byte { Axl = 1, Csv = 2, Manual = 3 }

/// <summary>
/// One directory number: a person's extension, a forwarding-only shortcut, a branch line and so on.
/// Blank strings mean "not known".
/// </summary>
public sealed record Extension(
    string Dn,
    string Name,
    string Department,
    string Kind,
    string Label,
    string Destination,
    ExtensionSource Source);

public static class ExtensionKinds
{
    public const string Person = "person";
    public const string Shortcut = "shortcut";
    public const string Site = "site";
    public const string Mobile = "mobile";
    public const string System = "system";
    public const string Other = "other";

    public static IReadOnlyList<string> All { get; } = new[] { Person, Shortcut, Site, Mobile, System, Other };

    /// <summary>Lower-cased kind; blank means <see cref="Other"/>.</summary>
    public static string Normalize(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? Other : kind.Trim().ToLowerInvariant();

    public static bool IsValid(string kind) => All.Contains(kind);
}

/// <summary>The limits of the Extension table (see Schema.sql) and the one place that checks them.</summary>
public static class ExtensionRules
{
    public const int DnLength = 64;
    public const int NameLength = 200;
    public const int DepartmentLength = 100;
    public const int LabelLength = 200;
    public const int DestinationLength = 64;

    /// <summary>What is wrong with this row, or null when it can be stored.</summary>
    public static string? Problem(Extension e)
    {
        if (string.IsNullOrWhiteSpace(e.Dn)) return "The number (dn) is empty.";
        if (e.Dn.Length > DnLength) return $"The number '{Shorten(e.Dn)}' is longer than {DnLength} characters.";
        if (e.Name.Length > NameLength) return $"The name of {e.Dn} is longer than {NameLength} characters.";
        if (e.Department.Length > DepartmentLength) return $"The department of {e.Dn} is longer than {DepartmentLength} characters.";
        if (e.Label.Length > LabelLength) return $"The label of {e.Dn} is longer than {LabelLength} characters.";
        if (e.Destination.Length > DestinationLength) return $"The destination of {e.Dn} is longer than {DestinationLength} characters.";
        if (!ExtensionKinds.IsValid(e.Kind))
            return $"The kind '{Shorten(e.Kind)}' of {Shorten(e.Dn)} is not one of: {string.Join(", ", ExtensionKinds.All)}.";

        return null;
    }

    private static string Shorten(string text) => text.Length <= 30 ? text : text[..30] + "...";
}
