using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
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

    public CucmUdsClient(ILogger<CucmUdsClient> logger) => _logger = logger;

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
        if (!settings.UdsEnabled) return null;
        if (string.IsNullOrWhiteSpace(settings.UdsHost)) return null;

        var url = BuildUdsUrl(settings, number);

        try
        {
            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = settings.TlsValidateCertificates
                    ? ValidateWithThumbprint(settings.TlsTrustedThumbprint)
                    : (req, cert, chain, errors) => true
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
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("UDS request to {Url} returned {StatusCode}", url, (int)response.StatusCode);
                return null;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
            if (candidates.Count == 0) candidates.Add(number);

            // UDS returns JSON by default. Try JSON first.
            var jsonName = TryParseUdsJson(body, number, candidates);
            if (jsonName is not null) return jsonName;

            // Some UDS deployments return XML.
            var xmlName = TryParseUdsXml(body, number, candidates);
            if (xmlName is not null) return xmlName;

            _logger.LogWarning("UDS response from {Url} was neither JSON nor XML: {Snippet}",
                url, Truncate(body, 500));
            return null;
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogWarning(ex, "UDS request to {Url} timed out", url);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "UDS request to {Url} failed", url);
            return null;
        }
    }

    private static string BuildUdsUrl(CucmSettings settings, string number)
    {
        var port = settings.UdsPort > 0 ? settings.UdsPort : settings.AxlPort;
        var encoded = Uri.EscapeDataString(number);
        return $"https://{settings.UdsHost}:{port}/cucm-uds/users?number={encoded}";
    }

    /// <summary>
    /// Tries to parse UDS JSON. Returns the display name only when the match is unambiguous.
    /// UDS may return users whose phoneNumber differs from the requested number; we check
    /// phoneNumber, homeNumber and mobileNumber, and reject when more than one user matches.
    /// </summary>
    private static string? TryParseUdsJson(string body, string requestedNumber, List<string> candidates)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            // Try the common shape: { "users": [ { "phoneNumber": "...", "displayName": "..." } ] }
            if (root.TryGetProperty("users", out var users) && users.ValueKind == JsonValueKind.Array)
            {
                return ResolveFromUdsUsers(users.EnumerateArray(), requestedNumber, candidates);
            }

            // Try array at root.
            if (root.ValueKind == JsonValueKind.Array)
            {
                var list = new List<JsonElement>();
                foreach (var item in root.EnumerateArray()) list.Add(item);
                return ResolveFromUdsUsers(list, requestedNumber, candidates);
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
    /// to requestedNumber in any normalized form) is accepted. The name is built as firstname + lastname when present,
    /// otherwise displayName. Ambiguous matches (more than one user matching the same number) are rejected.
    /// </summary>
    private static string? ResolveFromUdsUsers(IEnumerable<JsonElement> users, string requestedNumber, List<string> candidates)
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

            if (numbers.Any(n => !string.IsNullOrWhiteSpace(n) && candidates.Any(c => string.Equals(n, c, StringComparison.OrdinalIgnoreCase))))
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

    private static string? TryParseUdsXml(string body, string requestedNumber, List<string> candidates)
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

                if (numbers.Any(n => !string.IsNullOrWhiteSpace(n) && candidates.Any(c => string.Equals(n, c, StringComparison.OrdinalIgnoreCase))))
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

    private static Func<HttpRequestMessage, X509Certificate2?, X509Chain?, SslPolicyErrors, bool> ValidateWithThumbprint(string thumbprint)
    {
        if (string.IsNullOrEmpty(thumbprint))
            return (req, cert, chain, errors) => errors == SslPolicyErrors.None;

        return (req, cert, chain, errors) =>
        {
            if (errors == SslPolicyErrors.None && cert is not null)
            {
                var certThumb = cert.Thumbprint?.ToUpperInvariant() ?? string.Empty;
                return string.Equals(certThumb, thumbprint.ToUpperInvariant(), StringComparison.Ordinal);
            }

            return false;
        };
    }

    private static string Truncate(string value, int maxLength) =>
        value?.Length <= maxLength ? value : value[..maxLength] + "…";
}
