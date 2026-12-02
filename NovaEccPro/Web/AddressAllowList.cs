namespace NovaEccPro.Web;

/// <summary>
/// Decides whether the address a CUCM request came from is allowed by the configured list.
/// An empty list allows every address. Entries may be exact addresses (10.7.7.10) or a
/// trailing wildcard covering a whole range (10.7.7.* = 10.7.7.0 - 10.7.7.255).
/// </summary>
public static class AddressAllowList
{
    private static readonly char[] Separators = { ',', ';', ' ', '\t', '\n', '\r' };

    public static bool IsAllowed(string? address, string? patterns)
    {
        if (string.IsNullOrWhiteSpace(patterns)) return true;
        if (string.IsNullOrWhiteSpace(address)) return false;

        address = Normalize(address.Trim());

        foreach (var raw in patterns.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var pattern = Normalize(raw.Trim());
            if (pattern.Length == 0) continue;

            if (pattern == "*") return true;

            if (pattern.EndsWith('*'))
            {
                var prefix = pattern[..^1];
                if (prefix.Length > 0 && address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else if (string.Equals(address, pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Drops the IPv4-mapped IPv6 prefix so ::ffff:10.7.7.10 compares as 10.7.7.10.</summary>
    private static string Normalize(string value) =>
        value.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) ? value[7..] : value;
}
