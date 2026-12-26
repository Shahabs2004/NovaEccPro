using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace NovaEccPro.Web;

/// <summary>
/// Calls the CUCM User Directory API (UDS) /cucm-uds/users endpoint and resolves a number
/// to a user. Returns null when the number is ambiguous or UDS is unavailable.
/// </summary>
public class CucmUdsClient
{
    private readonly ILogger<CucmUdsClient> _logger;
    private readonly Func<CucmSettings, HttpMessageHandler>? _handlerFactory;

    public CucmUdsClient(ILogger<CucmUdsClient> logger) => _logger = logger;

    /// <summary>Test seam: supplies the transport instead of a real TLS handler.</summary>
    internal CucmUdsClient(ILogger<CucmUdsClient> logger, Func<CucmSettings, HttpMessageHandler> handlerFactory)
    {
        _logger = logger;
        _handlerFactory = handlerFactory;
    }

    /// <summary>
    /// Returns the resolved display name, or null when UDS is disabled, unreachable, or the result is ambiguous.
    /// For a single exact match (phoneNumber/homeNumber/mobileNumber), the name is built as
    /// firstname + lastname when those fields are present, otherwise displayName. Ambiguous matches are rejected.
    /// </summary>
    public virtual async Task<string?> ResolveAsync(
        CucmSettings settings,
        string number,
        CancellationToken cancellationToken)
    {
        var attempt = await QueryAsync(settings, number, cancellationToken);
        return attempt.Name;
    }

    /// <summary>
    /// Runs one lookup for the Test button and reports the real outcome: the HTTP status, the
    /// connection error, or the matched user.
    /// </summary>
    public virtual async Task<UdsTestResult> TestAsync(
        CucmSettings settings,
        string number,
        CancellationToken cancellationToken)
    {
        var attempt = await QueryAsync(settings, number, cancellationToken);

        if (attempt.Error is not null)
            return new UdsTestResult(false, attempt.Error);

        return attempt.Name is null
            ? new UdsTestResult(true, $"{attempt.Status} - no single user matches {number}.")
            : new UdsTestResult(true, $"{attempt.Status} - matched {attempt.Name}.");
    }

    private async Task<UdsAttempt> QueryAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        if (!settings.UdsEnabled) return UdsAttempt.Failed("UDS is disabled.");
        if (string.IsNullOrWhiteSpace(settings.UdsHost)) return UdsAttempt.Failed("UDS host is not configured.");

        var url = BuildUdsUrl(settings, number);

        try
        {
            using var handler = _handlerFactory?.Invoke(settings) ?? new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = TlsValidation.CreateCallback(
                    settings.TlsValidateCertificates, settings.TlsTrustedThumbprint)
            };

            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(settings.UdsTimeoutSeconds) };

            if (!string.IsNullOrEmpty(settings.UdsUser))
            {
                var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.UdsUser + ":" + settings.UdsPassword));
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
            }

            client.DefaultRequestHeaders.UserAgent.ParseAdd("NOVA ECC Pro");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");

            var response = await client.GetAsync(url, cancellationToken);
            var status = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("UDS request to {Url} returned {Status}", url, status);
                return UdsAttempt.Failed($"UDS request failed: {status} from {url}.");
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var candidates = Candidates(number);

            // UDS returns JSON by default. Try JSON first.
            // Check if the body is valid JSON first, so we can distinguish between
            // 'valid JSON with 0 results' (a normal outcome) and 'not JSON at all'.
            bool isJson = false;
            string? jsonName = null;
            try
            {
                using var _ = JsonDocument.Parse(body);
                isJson = true;
                jsonName = TryParseUdsJson(body, candidates);
            }
            catch
            {
                // Not valid JSON; fall through to XML parsing below.
            }

            if (isJson)
            {
                // Valid JSON: even when no users matched (0 results), this is a normal
                // outcome, not an error. Return null without trying XML or logging a warning.
                return new UdsAttempt(jsonName, status, null);
            }

            // Some UDS deployments return XML.
            var xmlName = TryParseUdsXml(body, candidates);
            if (xmlName is not null) return new UdsAttempt(xmlName, status, null);

            _logger.LogWarning("UDS response from {Url} was neither JSON nor XML: {Snippet}",
                url, Truncate(body, 500));
            return new UdsAttempt(null, status, null);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "UDS request to {Url} timed out", url);
            return UdsAttempt.Failed($"UDS request to {url} timed out after {settings.UdsTimeoutSeconds}s.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "UDS request to {Url} failed", url);
            return UdsAttempt.Failed($"UDS request to {url} failed: {ex.Message}");
        }
    }

    private static string BuildUdsUrl(CucmSettings settings, string number)
    {
        var port = settings.UdsPort > 0 ? settings.UdsPort : settings.AxlPort;
        var encoded = Uri.EscapeDataString(number);
        return $"https://{settings.UdsHost}:{port}/cucm-uds/users?number={encoded}";
    }

    /// <summary>Normalized forms of the requested number, used for both the JSON and XML matches.</summary>
    private static List<string> Candidates(string number)
    {
        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add(number);
        return candidates;
    }

    /// <summary>
    /// True when the user's number equals the requested number in any normalized form. UDS reports
    /// numbers formatted as the user typed them, so both sides are normalized before comparing.
    /// </summary>
    private static bool Matches(string? userNumber, List<string> candidates)
    {
        if (string.IsNullOrWhiteSpace(userNumber)) return false;

        return Candidates(userNumber).Any(candidate => candidates.Contains(candidate, StringComparer.Ordinal));
    }

    /// <summary>
    /// Tries to parse UDS JSON. Returns the display name only when the match is unambiguous.
    /// UDS may return users whose phoneNumber differs from the requested number; we check
    /// phoneNumber, homeNumber and mobileNumber, and reject when more than one user matches.
    /// </summary>
    private static string? TryParseUdsJson(string body, List<string> candidates)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            // Try the common shape: { "users": [ { "phoneNumber": "...", "displayName": "..." } ] }
            if (root.TryGetProperty("users", out var users) && users.ValueKind == JsonValueKind.Array)
            {
                return ResolveFromUdsUsers(users.EnumerateArray(), candidates);
            }

            // Try array at root.
            if (root.ValueKind == JsonValueKind.Array)
            {
                var list = new List<JsonElement>();
                foreach (var item in root.EnumerateArray()) list.Add(item);
                return ResolveFromUdsUsers(list, candidates);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves a UDS user list. Only a single exact match (phoneNumber/homeNumber/mobileNumber equal
    /// to the requested number in any normalized form) is accepted. The name is built as
    /// firstname + lastname when present, otherwise displayName. Ambiguous matches are rejected.
    /// </summary>
    private static string? ResolveFromUdsUsers(IEnumerable<JsonElement> users, List<string> candidates)
    {
        var matchedUser = (JsonElement?)null;
        var matchedCount = 0;

        foreach (var u in users)
        {
            var numbers = new[]
            {
                GetOptionalString(u, "phoneNumber"),
                GetOptionalString(u, "homeNumber"),
                GetOptionalString(u, "mobileNumber")
            };

            if (numbers.Any(n => Matches(n, candidates)))
            {
                matchedCount++;
                matchedUser = u;
            }
        }

        // Never pick an ambiguous result.
        if (matchedCount != 1 || matchedUser is null) return null;

        var matched = (JsonElement)matchedUser!;

        // Prefer firstname + lastname when both are present.
        var first = GetOptionalString(matched, "firstName")
                    ?? GetOptionalString(matched, "firstname");
        var last = GetOptionalString(matched, "lastName")
                   ?? GetOptionalString(matched, "lastname");

        if (!string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(last))
            return $"{first} {last}";

        // Fall back to displayName.
        return GetOptionalString(matched, "displayName")
               ?? GetOptionalString(matched, "display")
               ?? GetOptionalString(matched, "name");
    }

    private static string? GetOptionalString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    private static string? TryParseUdsXml(string body, List<string> candidates)
    {
        try
        {
            var document = XDocument.Parse(body);
            var matchedUser = (XElement?)null;
            var matchedCount = 0;

            // Look for user elements with phoneNumber/homeNumber/mobileNumber.
            foreach (var userElement in document.Descendants())
            {
                var local = userElement.Name.LocalName.ToLowerInvariant();
                if (local is not ("user" or "person" or "contact")) continue;

                var numbers = new[]
                {
                    GetElementValue(userElement, "phoneNumber"),
                    GetElementValue(userElement, "homeNumber"),
                    GetElementValue(userElement, "mobileNumber")
                };

                if (numbers.Any(n => Matches(n, candidates)))
                {
                    matchedCount++;
                    matchedUser = userElement;
                }
            }

            // Never pick an ambiguous result.
            if (matchedCount != 1 || matchedUser is null) return null;

            var matched = (XElement)matchedUser!;

            // Prefer firstname + lastname when both are present.
            var first = GetElementValue(matched, "firstName")
                        ?? GetElementValue(matched, "firstname");
            var last = GetElementValue(matched, "lastName")
                       ?? GetElementValue(matched, "lastname");

            if (!string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(last))
                return $"{first} {last}";

            // Fall back to displayName.
            return GetElementValue(matched, "displayName")
                   ?? GetElementValue(matched, "display")
                   ?? GetElementValue(matched, "name");
        }
        catch
        {
            return null;
        }
    }

    private static string? GetElementValue(XElement element, string localName) =>
        element.Elements()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase))
            ?.Value;

    internal static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLength ? value : value[..maxLength] + "…";
    }

    /// <summary>Outcome of one UDS call: the name, the HTTP status, or the connection error.</summary>
    private sealed record UdsAttempt(string? Name, string? Status, string? Error)
    {
        public static UdsAttempt Failed(string error) => new(null, null, error);
    }
}

/// <summary>Result of the UDS Test button: whether the connection worked and what to show.</summary>
public sealed record UdsTestResult(bool Ok, string Message);
