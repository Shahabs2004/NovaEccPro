using System.Text.RegularExpressions;

namespace NovaEccPro.Web;

/// <summary>Removes secrets from text that can reach a log line, a failure reason or a status message.</summary>
internal static class LogRedaction
{
    private static readonly Regex UrlUserInfo = new(@"(://)[^/@\s]+@", RegexOptions.Compiled);
    private static readonly Regex AuthorizationValue = new(@"(?i)\b(Authorization\s*[:=]\s*)(?:Basic|Bearer)?\s*[^\s,;]+", RegexOptions.Compiled);
    private static readonly Regex BasicToken = new(@"(?i)\b(Basic|Bearer)\s+[A-Za-z0-9+/=._~-]+", RegexOptions.Compiled);

    public static string Redact(string? value, CucmSettings? settings)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var text = value;
        if (!string.IsNullOrEmpty(settings?.AxlPassword))
            text = text.Replace(settings.AxlPassword, "***", StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(settings?.UdsPassword))
            text = text.Replace(settings.UdsPassword, "***", StringComparison.Ordinal);

        text = UrlUserInfo.Replace(text, "$1***@");
        text = AuthorizationValue.Replace(text, "$1***");
        text = BasicToken.Replace(text, "$1 ***");
        return text;
    }
}

/// <summary>
/// Fixed retry timing for the AXL directory refresh before the first snapshot.
/// No setting controls these values.
/// </summary>
internal static class AxlRetryPolicy
{
    public static readonly TimeSpan FirstFastDelay = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan SecondFastDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan LaterFastDelay = TimeSpan.FromSeconds(60);
    public const int MaxFastAttempts = 10;
    public static readonly TimeSpan WarningInterval = TimeSpan.FromSeconds(60);

    /// <summary>The normal refresh delay: AxlRefreshSeconds, never less than 10 s.</summary>
    public static TimeSpan NormalDelay(CucmSettings settings) =>
        TimeSpan.FromSeconds(Math.Max(10, settings.AxlRefreshSeconds));

    /// <summary>Delay for the fast attempt at the given zero-based index: 10 s, 30 s, then 60 s.</summary>
    public static TimeSpan FastDelay(int fastAttemptIndex) => fastAttemptIndex switch
    {
        0 => FirstFastDelay,
        1 => SecondFastDelay,
        _ => LaterFastDelay
    };

    /// <summary>
    /// True for HTTP 401/403 or an AXL fault that says authentication failed.
    /// Fast retries are off for these, so a wrong password cannot lock the AXL account.
    /// </summary>
    public static bool IsAuthFailure(int? httpStatus, string? errorText)
    {
        if (httpStatus is 401 or 403) return true;
        if (string.IsNullOrEmpty(errorText)) return false;

        return errorText.Contains("authentication failed", StringComparison.OrdinalIgnoreCase)
            || errorText.Contains("authentication failure", StringComparison.OrdinalIgnoreCase)
            || errorText.Contains("authenticationfailure", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Builds the short failure reason that goes into a log line.</summary>
    public static string BuildReason(int? httpStatus, string? errorType, string? errorText)
    {
        if (string.Equals(errorType, "Empty", StringComparison.Ordinal))
            return string.IsNullOrEmpty(errorText) ? "0 rows" : errorText;

        if (!string.IsNullOrEmpty(errorType))
            return string.IsNullOrEmpty(errorText) ? errorType : $"{errorType}: {errorText}";

        if (httpStatus is int status)
            return string.IsNullOrWhiteSpace(errorText) ? $"HTTP {status}" : $"HTTP {status} {errorText.Trim()}";

        return string.IsNullOrWhiteSpace(errorText) ? "unknown error" : errorText;
    }
}

/// <summary>Limits a warning to one line per minute; the first failure always logs.</summary>
internal sealed class WarningLimiter
{
    private readonly Func<DateTimeOffset> _clock;
    private DateTimeOffset? _lastWarning;

    public WarningLimiter(Func<DateTimeOffset> clock) => _clock = clock;

    public void Reset() => _lastWarning = null;

    public bool ShouldLog()
    {
        var now = _clock();
        if (_lastWarning is { } last && now - last < AxlRetryPolicy.WarningInterval) return false;
        _lastWarning = now;
        return true;
    }
}
