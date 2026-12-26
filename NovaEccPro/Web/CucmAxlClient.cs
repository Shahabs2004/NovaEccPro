using System.Net;
using System.Net.Http.Headers;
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
        var outcome = await QueryDetailedAsync(settings, cancellationToken);
        return outcome.Rows;
    }

    /// <summary>
    /// Runs the AXL SQL query and returns the rows with the failure details: HTTP status,
    /// error type and redacted error text. Secrets never appear in the returned text.
    /// </summary>
    public virtual async Task<AxlQueryResult> QueryDetailedAsync(
        CucmSettings settings,
        CancellationToken cancellationToken)
    {
        var attempt = await ExecuteAsync(settings, cancellationToken);
        return new AxlQueryResult(attempt.Rows, attempt.HttpStatus, attempt.ErrorType, attempt.ErrorText);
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
        if (!settings.AxlEnabled)
            return AxlAttempt.Failed("Configuration", "AXL is disabled.");
        if (string.IsNullOrWhiteSpace(settings.AxlHost))
            return AxlAttempt.Failed("Configuration", "AXL host is not configured.");

        var requestUrl = BuildAxlUrl(settings);
        var url = LogRedaction.Redact(requestUrl, settings);
        var soapAction = BuildSoapAction(settings);

        string requestBody;
        try
        {
            requestBody = BuildExecuteSqlQueryRequest(settings.AxlQuery, settings);
        }
        catch (ArgumentException ex)
        {
            var message = LogRedaction.Redact(ex.Message, settings);
            _logger.LogWarning("AXL query rejected: {Message}", message);
            return AxlAttempt.Failed(nameof(ArgumentException), message, message);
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
            var response = await client.PostAsync(requestUrl, content, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var status = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();

            if (!response.IsSuccessStatusCode)
            {
                var fault = ParseFaultString(body);
                var safeFault = fault is null ? null : LogRedaction.Redact(fault, settings);
                _logger.LogWarning("AXL query to {Url} returned {Status}: {Body}",
                    url, status, LogRedaction.Redact(Truncate(body, 2000), settings));

                var reasonPhrase = response.ReasonPhrase?.Trim() ?? string.Empty;
                var errorText = safeFault is null
                    ? (reasonPhrase.Length > 0 ? reasonPhrase : status)
                    : (reasonPhrase.Length > 0 ? $"{reasonPhrase}: {safeFault}" : safeFault);
                var message = safeFault is null
                    ? $"AXL query failed: {status} from {url}."
                    : $"AXL query failed: {status} - {safeFault}";
                return AxlAttempt.Failed(errorType: null, errorText, message, (int)response.StatusCode);
            }

            var rows = ParseAxlResponse(body);
            _logger.LogInformation("AXL query to {Url} returned {Status} with {Rows} rows", url, status, rows.Count);
            return new AxlAttempt(rows, $"{status} - {rows.Count} row(s) returned.", (int)response.StatusCode, null, null);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("AXL query to {Url} timed out: {Error}", url, LogRedaction.Redact(ex.Message, settings));
            var message = $"AXL query to {url} timed out after {settings.AxlTimeoutSeconds}s.";
            return AxlAttempt.Failed(nameof(TaskCanceledException), message, message);
        }
        catch (Exception ex)
        {
            var safeError = LogRedaction.Redact(ex.Message, settings);
            _logger.LogWarning("AXL query to {Url} failed: {ErrorType}: {Error}", url, ex.GetType().Name, safeError);
            var message = $"AXL query to {url} failed: {safeError}";
            return AxlAttempt.Failed(ex.GetType().Name, message, message);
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
            ServerCertificateCustomValidationCallback = TlsValidation.CreateCallback(
                settings.TlsValidateCertificates, settings.TlsTrustedThumbprint)
        };
    }

    internal static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLength ? value : value[..maxLength] + "…";
    }

    /// <summary>Outcome of one AXL call, including the message the Test button shows.</summary>
    private sealed record AxlAttempt(
        IReadOnlyList<AxlRow>? Rows,
        string Message,
        int? HttpStatus = null,
        string? ErrorType = null,
        string? ErrorText = null)
    {
        public static AxlAttempt Failed(string? errorType, string errorText, string? message = null, int? httpStatus = null) =>
            new(null, message ?? errorText, httpStatus, errorType, errorText);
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

/// <summary>Outcome of one AXL query: the rows, or the HTTP status and error details.</summary>
public sealed record AxlQueryResult(IReadOnlyList<CucmAxlClient.AxlRow>? Rows, int? HttpStatus, string? ErrorType, string? ErrorText)
{
    public bool Ok => Rows is not null;
}
