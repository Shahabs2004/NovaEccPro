namespace NovaEccPro;

public static class PhoneNormalizer
{
    public static string CountryCode { get; private set; } = "98";
    public static string TrunkPrefix { get; private set; } = "0";
    public static string InternationalPrefix { get; private set; } = "00";

    public static void Configure(string? countryCode, string? trunkPrefix, string? internationalPrefix)
    {
        CountryCode = string.IsNullOrWhiteSpace(countryCode) ? "98" : countryCode.Trim();
        TrunkPrefix = string.IsNullOrWhiteSpace(trunkPrefix) ? "0" : trunkPrefix.Trim();
        InternationalPrefix = string.IsNullOrWhiteSpace(internationalPrefix) ? "00" : internationalPrefix.Trim();
    }

    public static bool IsPhoneLike(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        foreach (var c in value)
        {
            if (char.IsDigit(c)) continue;
            if (c is ' ' or '-' or '+' or '(' or ')' or '.') continue;
            return false;
        }
        return value.Any(char.IsDigit);
    }

    public static string Normalize(string? number)
    {
        if (string.IsNullOrWhiteSpace(number)) return string.Empty;
        var digits = new System.Text.StringBuilder(number.Length);
        foreach (var c in number) if (char.IsDigit(c)) digits.Append(c);
        var s = digits.ToString();
        if (s.Length == 0) return number.Trim();

        if (!string.IsNullOrEmpty(InternationalPrefix) && s.StartsWith(InternationalPrefix, StringComparison.Ordinal))
        {
            var rest = s.Substring(InternationalPrefix.Length);
            if (!string.IsNullOrEmpty(CountryCode) && rest.StartsWith(CountryCode, StringComparison.Ordinal) && rest.Length >= 8)
                s = rest.Substring(CountryCode.Length);
            else
                s = rest;
        }
        else if (!string.IsNullOrEmpty(TrunkPrefix) && s.StartsWith(TrunkPrefix, StringComparison.Ordinal) && s.Length > 1)
        {
            s = s.Substring(TrunkPrefix.Length);
        }

        return s;
    }

    public static System.Collections.Generic.IEnumerable<string> NormalizeCandidates(string? number)
    {
        var result = new System.Collections.Generic.List<string>();
        void Add(string value) { if (!string.IsNullOrWhiteSpace(value) && !result.Contains(value, System.StringComparer.Ordinal)) result.Add(value); }
        if (string.IsNullOrWhiteSpace(number)) yield break;
        var digits = new System.Text.StringBuilder(number.Length);
        foreach (var c in number) if (char.IsDigit(c)) digits.Append(c);
        var d = digits.ToString();
        if (d.Length == 0) yield break;
        Add(d);

        if (!string.IsNullOrEmpty(InternationalPrefix) && d.StartsWith(InternationalPrefix, StringComparison.Ordinal))
        {
            var x = d.Substring(InternationalPrefix.Length);
            Add(x);
            if (!string.IsNullOrEmpty(CountryCode) && x.StartsWith(CountryCode, StringComparison.Ordinal) && x.Length > 8)
                Add(x.Substring(CountryCode.Length));
        }
        if (!string.IsNullOrEmpty(TrunkPrefix) && d.StartsWith(TrunkPrefix, StringComparison.Ordinal) && !d.StartsWith(InternationalPrefix ?? "", StringComparison.Ordinal) && d.Length > 1)
            Add(d.Substring(TrunkPrefix.Length));
        if (!string.IsNullOrEmpty(CountryCode) && d.StartsWith(CountryCode, StringComparison.Ordinal) && d.Length > 8)
            Add(d.Substring(CountryCode.Length));
        if (!string.IsNullOrEmpty(TrunkPrefix) && !string.IsNullOrEmpty(CountryCode) && d.StartsWith(TrunkPrefix + CountryCode, StringComparison.Ordinal))
            Add(d.Substring((TrunkPrefix + CountryCode).Length));

        foreach (var candidate in result) yield return candidate;
    }
}