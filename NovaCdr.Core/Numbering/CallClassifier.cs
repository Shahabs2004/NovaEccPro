using System.Text;
using NovaCdr.Core.Cdr;

namespace NovaCdr.Core.Numbering;

public enum Direction { Internal, Incoming, Outgoing, Other }

public sealed class CallClassifier
{
    private readonly NumberingSettings _settings;

    public CallClassifier(NumberingSettings settings) =>
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    public Direction GetDirection(string calling, string finalCalled)
    {
        if (string.IsNullOrEmpty(calling) || string.IsNullOrEmpty(finalCalled))
            return Direction.Other;

        var from = IsInternalNumber(calling);
        var to = IsConferenceId(finalCalled) || IsInternalNumber(finalCalled);

        return (from, to) switch
        {
            (true, true) => Direction.Internal,
            (true, false) => Direction.Outgoing,
            (false, true) => Direction.Incoming,
            _ => Direction.Other
        };
    }

    /// <summary>A call placed by the phone system itself (for example a voicemail transfer try) that never talked.</summary>
    public bool IsSystemAttempt(CdrRecord r)
    {
        var bySystem = _settings.SystemNumbers.Contains(r.Calling)
            || _settings.SystemDevicePatterns.Any(p => DeviceMatches(r.OrigDevice, p));

        return bySystem && (r.ConnectUtc is null || r.DurationSeconds == 0);
    }

    public bool IsForwarded(CdrRecord r) =>
        !string.IsNullOrEmpty(r.OriginalCalled)
        && !string.IsNullOrEmpty(r.FinalCalled)
        && r.OriginalCalled != r.FinalCalled
        && r.LastRedirectReason != 0
        && !IsConference(r);

    public bool IsConference(CdrRecord r) => IsConferenceId(r.FinalCalled);

    /// <summary>The forms a typed number may be stored as: as typed, and without an outside-line prefix.</summary>
    public IReadOnlyList<string> SearchForms(string typed)
    {
        var number = Clean(typed);
        if (number.Length == 0) return Array.Empty<string>();

        var forms = new List<string> { number };
        if (number.Length <= _settings.InternalMaxDigits) return forms;

        foreach (var prefix in _settings.OutsidePrefixes)
        {
            if (string.IsNullOrEmpty(prefix) || !number.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            var rest = number[prefix.Length..];
            if (rest.Length > _settings.InternalMaxDigits && !forms.Contains(rest))
                forms.Add(rest);
        }

        return forms;
    }

    private bool IsInternalNumber(string number) =>
        number.Length >= 1
        && number.Length <= _settings.InternalMaxDigits
        && number.All(char.IsAsciiDigit);

    private static bool IsConferenceId(string number) =>
        number is { Length: > 1 } && number[0] == 'b' && number.Skip(1).All(char.IsAsciiDigit);

    private static bool DeviceMatches(string device, string pattern)
    {
        if (string.IsNullOrEmpty(pattern) || pattern == "*") return false;

        return pattern.EndsWith('*')
            ? device.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
            : device.Equals(pattern, StringComparison.OrdinalIgnoreCase);
    }

    private static string Clean(string? typed)
    {
        var result = new StringBuilder();
        foreach (var c in typed ?? string.Empty)
        {
            if (char.IsWhiteSpace(c) || c is '-' or '(' or ')') continue;

            if (c is >= '۰' and <= '۹') result.Append((char)('0' + (c - '۰')));       // Persian
            else if (c is >= '٠' and <= '٩') result.Append((char)('0' + (c - '٠')));  // Arabic-Indic
            else result.Append(c);
        }

        return result.ToString();
    }
}
