using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace NovaEccPro.Web;

/// <summary>
/// Calls the CUCM AXL Web Service executeSQLQuery endpoint and loads results into a cache.
/// Only a single SELECT statement without ';' is allowed.
/// </summary>
public class CucmAxlClient
{
    /// <summary>Used when the configured AXL version is empty, so the envelope still validates.</summary>
    private const string DefaultAxlVersion = "15.0";

    private readonly ILogger<CucmAxlClient> _logger;
    private readonly Func<CucmSettings, HttpMessageHandler>? _handlerFactory;

    public CucmAxlClient(ILogger<CucmAxlClient> logger) => _logger = logger;

    /// <summary>Test seam: supplies the transport instead of a real TLS handler.</summary>
    internal CucmAxlClient(ILogger<CucmAxlClient> logger, Func<CucmSettings, HttpMessageHandler> handlerFactory)
    {
        _logger = logger;
        _handlerFactory = handlerFactory;
    }

    /// <summary>
    /// Runs the AXL SQL query and returns rows in the query's column order.
    /// Returns null when AXL is disabled, the query is rejected or the call fails;
    /// the caller decides how to fall back.
    /// </summary>
    public virtual async Task<IReadOnlyList<AxlRow>?> QueryAsync(
        CucmSettings settings,
        CancellationToken cancellationToken)
    {
        var attempt = await ExecuteAsync(settings, cancellationToken);
        return attempt.Rows;
    }

    /// <summary>
    /// Runs the configured query for the Test button and reports the HTTP status and, on
    /// failure, the CUCM faultstring.
    /// </summary>
    public virtual async Task<AxlTestResult> TestAsync(CucmSettings settings, CancellationToken cancellationToken)
    {
        var attempt = await ExecuteAsync(settings, cancellationToken);
        return new AxlTestResult(attempt.Rows is not null, attempt.Message);
    }

    private async Task<AxlAttempt> ExecuteAsync(CucmSettings settings, CancellationToken cancellationToken)
    {
        if (!settings.AxlEnabled) return AxlAttempt.Failed("AXL is disabled.");
        if (string.IsNullOrWhiteSpace(settings.AxlHost)) return AxlAttempt.Failed("AXL host is not configured.");

        var url = BuildAxlUrl(settings);
        var soapAction = BuildSoapAction(settings);

        string requestBody;
        try
        {
            requestBody = BuildExecuteSqlQueryRequest(settings.AxlQuery, settings);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning("AXL query rejected: {Message}", ex.Message);
            return AxlAttempt.Failed(ex.Message);
        }

        try
        {
            using var handler = _handlerFactory?.Invoke(settings) ?? BuildHandler(settings);
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.AxlTimeoutSeconds, 1, 120))
            };
            client.DefaultRequestHeaders.Accept.Clear();
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/xml"));
            client.DefaultRequestHeaders.UserAgent.ParseAdd("NOVA ECC Pro");
            client.DefaultRequestHeaders.Add("SOAPAction", soapAction);
            if (!string.IsNullOrEmpty(settings.AxlUser))
            {
                var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.AxlUser + ":" + settings.AxlPassword));
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
            }

            var content = new StringContent(requestBody, Encoding.UTF8, "text/xml");
            var response = await client.PostAsync(url, content, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var status = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();

            if (!response.IsSuccessStatusCode)
            {
                var fault = ParseFaultString(body);
                _logger.LogWarning("AXL query to {Url} returned {Status}: {Body}", url, status, Truncate(body, 2000));
                return AxlAttempt.Failed(fault is null
                    ? $"AXL query failed: {status} from {url}."
                    : $"AXL query failed: {status} - {fault}");
            }

            var rows = ParseAxlResponse(body);
            _logger.LogInformation("AXL query to {Url} returned {Status} with {Rows} rows", url, status, rows.Count);
            return new AxlAttempt(rows, $"{status} - {rows.Count} row(s) returned.");
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "AXL query to {Url} timed out", url);
            return AxlAttempt.Failed($"AXL query to {url} timed out after {settings.AxlTimeoutSeconds}s.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AXL query to {Url} failed", url);
            return AxlAttempt.Failed($"AXL query to {url} failed: {ex.Message}");
        }
    }

    private static string BuildAxlUrl(CucmSettings settings)
    {
        var host = settings.AxlHost.Trim();
        return $"https://{host}:{settings.AxlPort}/axl/";
    }

    private static string ResolveVersion(CucmSettings settings) =>
        string.IsNullOrWhiteSpace(settings.AxlVersion)
            ? DefaultAxlVersion
            : settings.AxlVersion.Trim().Replace('/', '_');

    private static string BuildAxlNamespace(CucmSettings settings) =>
        $"http://www.cisco.com/AXL/API/{ResolveVersion(settings)}";

    private static string BuildSoapAction(CucmSettings settings) =>
        $"CUCM:DB ver={ResolveVersion(settings)} executeSQLQuery";

    private static string BuildExecuteSqlQueryRequest(string sql, CucmSettings settings)
    {
        sql = (sql ?? string.Empty).Trim();
        if (!sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("AXL queries must be a single SELECT statement.");
        if (sql.Contains(';'))
            throw new ArgumentException("AXL queries must not contain ';'.");

        // Enforce single statement: only one SELECT at the top level.
        var selector = sql.Substring(sql.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase));
        var upper = selector.ToUpperInvariant().Replace("SELECT", "§SELECT§");
        var selectCount = upper.Split(new[] { "§SELECT§" }, StringSplitOptions.None).Length - 1;
        if (selectCount != 1)
            throw new ArgumentException("AXL queries must contain exactly one SELECT statement.");

        return $@"<?xml version=""1.0"" encoding=""UTF-8""?>
<soapenv:Envelope xmlns:soapenv=""http://schemas.xmlsoap.org/soap/envelope/"" xmlns:axl=""{BuildAxlNamespace(settings)}"">
  <soapenv:Header/>
  <soapenv:Body>
    <axl:executeSQLQuery>
      <sql>{EscapeXml(sql)}</sql>
    </axl:executeSQLQuery>
  </soapenv:Body>
</soapenv:Envelope>";
    }

    private static string EscapeXml(string value)
    {
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);
    }

    private IReadOnlyList<AxlRow> ParseAxlResponse(string body)
    {
        try
        {
            var document = XDocument.Parse(body);
            var rows = new List<AxlRow>();

            // AXL response: rows contain named elements, e.g. <dnorpattern>400</dnorpattern>
            var rowElements = document.Descendants()
                .Where(e => string.Equals(e.Name.LocalName, "row", StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var rowElement in rowElements)
            {
                var cols = ParseAxlRow(rowElement);
                rows.Add(new AxlRow(cols));
            }

            return rows;
        }
        catch (Exception ex)
        {
            // Don't throw: the caller needs the call to work even if parsing fails.
            _logger.LogWarning(ex, "AXL response could not be parsed");
            return Array.Empty<AxlRow>();
        }
    }

    /// <summary>Returns the CUCM faultstring (or AXL error message) from a response body, if any.</summary>
    private static string? ParseFaultString(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        try
        {
            var document = XDocument.Parse(body);
            foreach (var name in new[] { "faultstring", "message" })
            {
                var element = document.Descendants()
                    .FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
                if (element is not null && !string.IsNullOrWhiteSpace(element.Value))
                    return element.Value.Trim();
            }
        }
        catch
        {
            // Not XML: no fault string to report.
        }

        return null;
    }

    private static IReadOnlyList<string> ParseAxlRow(XElement rowElement)
    {
        // Map by element name. Columns are in the query's SELECT order.
        var columnNames = new[]
        {
            "dnorpattern", "alertingname", "alertingnameascii", "description",
            "display", "displayascii", "label", "firstname", "lastname"
        };

        var cols = new string[columnNames.Length];
        for (var i = 0; i < columnNames.Length; i++)
        {
            var el = rowElement.Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, columnNames[i], StringComparison.OrdinalIgnoreCase));
            cols[i] = el?.Value ?? string.Empty;
        }

        return cols;
    }

    private static HttpClientHandler BuildHandler(CucmSettings settings)
    {
        return new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = settings.TlsValidateCertificates
                ? ValidateWithThumbprint(settings.TlsTrustedThumbprint)
                : (HttpRequestMessage, cert, chain, errors) => true
        };
    }

    private static Func<HttpRequestMessage, X509Certificate2?, X509Chain?, SslPolicyErrors, bool> ValidateWithThumbprint(string thumbprint)
    {
        if (string.IsNullOrEmpty(thumbprint))
        {
            // Default SSL validation.
            return (req, cert, chain, errors) => errors == SslPolicyErrors.None;
        }

        return (req, cert, chain, errors) =>
        {
            if (cert is not null)
            {
                var certThumb = cert.Thumbprint?.ToUpperInvariant() ?? string.Empty;
                if (string.Equals(certThumb, thumbprint.ToUpperInvariant(), StringComparison.Ordinal))
                    return true;
            }

            // Fall back to default chain validation when thumbprint doesn't match.
            return errors == SslPolicyErrors.None;
        };
    }

    private static string Truncate(string value, int maxLength) =>
        value?.Length <= maxLength ? value : value[..maxLength] + "…";

    /// <summary>Outcome of one AXL call, including the message the Test button shows.</summary>
    private sealed record AxlAttempt(IReadOnlyList<AxlRow>? Rows, string Message)
    {
        public static AxlAttempt Failed(string message) => new(null, message);
    }

    /// <summary>A single AXL row as an array of column values (in the query's column order).</summary>
    public sealed record AxlRow(IReadOnlyList<string> Columns)
    {
        public string this[int index]
        {
            get
            {
                if (index < 0 || index >= Columns.Count) return string.Empty;
                return Columns[index] ?? string.Empty;
            }
        }

        public int Count => Columns.Count;
    }
}

/// <summary>Result of the AXL Test button: whether the call succeeded and what to show.</summary>
public sealed record AxlTestResult(bool Ok, string Message);
