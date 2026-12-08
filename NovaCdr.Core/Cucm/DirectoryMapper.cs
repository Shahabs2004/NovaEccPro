using NovaCdr.Core.Data;

namespace NovaCdr.Core.Cucm;

public static class DirectoryMapper
{
    public static IReadOnlyList<Extension> ToExtensions(IEnumerable<AxlDirectoryRow> rows)
    {
        var result = new List<Extension>();
        foreach (var group in rows.Where(r => !string.IsNullOrWhiteSpace(r.Dn)).GroupBy(r => r.Dn.Trim(), StringComparer.Ordinal))
        {
            var dn = group.Key;
            if (dn.Length > ExtensionRules.DnLength) continue;

            var list = group.ToList();
            var person = list.Select(r => $"{r.FirstName} {r.LastName}".Trim()).FirstOrDefault(n => n.Length > 0);
            var name = person
                       ?? First(list, r => r.Display) ?? First(list, r => r.AlertingName) ?? First(list, r => r.Description)
                       ?? "";
            var label = First(list, r => r.Label) ?? "";
            var forward = First(list, r => r.ForwardAll) ?? "";
            var hasDevice = list.Any(r => r.HasDevice);

            string kind;
            if (hasDevice) kind = ExtensionKinds.Person;
            else if (forward.Length > 0)
            {
                kind = ExtensionKinds.Shortcut;
                if (name.Length == 0) name = label;
            }
            else kind = ExtensionKinds.Other;

            result.Add(new Extension(
                dn, Cut(name, ExtensionRules.NameLength), "", kind, Cut(label, ExtensionRules.LabelLength),
                Cut(forward, ExtensionRules.DestinationLength), ExtensionSource.Axl));
        }

        return result;
    }

    private static string? First(List<AxlDirectoryRow> rows, Func<AxlDirectoryRow, string> pick) =>
        rows.Select(pick).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}
