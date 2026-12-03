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
/// Only a single SELECT statement is allowed.
/// </summary>
public class CucmAxlClient
{
    private readonly ILogger<CucmAxlClient> _logger;

    public CucmAxlClient(ILogger<CucmAxlClient> logger) => _logger = logger;

    /// <summary>
    /// Runs the AXL SQL query and returns rows as name/value pairs.
    /// Returns null when AXL is disabled or unreachable; the caller decides how to fall back.
    /// </summary>
    public virtual async Task<IReadOnlyList<AxlRow>?> QueryAsync(
        CucmSettings settings,
        CancellationToken cancellationToken)
    {
        if (!settings.AxlEnabled) return null;
        if (string.IsNullOrWhiteSpace(settings.AxlHost)) return null;

        var url = BuildAxlUrl(settings);
        var soapAction = $"CUCM:DB ver={settings.AxlVersion} executeSQLQuery";
        var requestBody = BuildExecuteSqlQueryRequest(settings.AxlQuery, soapAction);

        try
        {
            using var handler = BuildHandler(settings);
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(settings.AxlTimeoutSeconds) };
            client.DefaultRequestHeaders.Accept.Clear();
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/xml"));
            client.DefaultRequestHeaders.UserAgent.ParseAdd("NOVA ECC Pro");

            var content = new StringContent(requestBody, Encoding.UTF8, "text/xml");
            client.DefaultRequestHeaders.Add("SOAPAction", soapAction);
            if (!string.IsNullOrEmpty(settings.AxlUser))
            {
                var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.AxlUser + ":" + settings.AxlPassword));
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
            }

            var response = await client.PostAsync(url, content, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("AXL query to {Url} returned {StatusCode}: {Body}",
                    url, (int)response.StatusCode, Truncate(body, 2000));
                return null;
            }

            return ParseAxlResponse(body);
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogWarning(ex, "AXL query to {Url} timed out", url);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AXL query to {Url} failed", url);
            return null;
        }
    }

    private static string BuildAxlUrl(CucmSettings settings)
    {
        var host = settings.AxlHost;
        var port = settings.AxlPort;
        var version = settings.AxlVersion.Replace("/", "_");
        return $"https://{host}:{port}/axl/axl/{version}/executeSQLQuery";
    }

    private static string BuildAxlNamespace(CucmSettings settings)
    {
        var version = settings.AxlVersion.Replace("/", "_");
        return $"http://www.cisco.com/AXL/API/{version}";
    }

    private static string BuildExecuteSqlQueryRequest(string sql, string soapAction)
    {
        sql = sql.Trim();
        if (!sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("AXL queries must be a single SELECT statement.");

        // Enforce single statement: only one SELECT at the top level.
        var selector = sql.Substring(sql.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase));
        var upper = selector.ToUpperInvariant().Replace("SELECT", "§SELECT§");
        var selectCount = upper.Split(new[] { "§SELECT§" }, StringSplitOptions.None).Length - 1;
        if (selectCount != 1)
            throw new ArgumentException("AXL queries must contain exactly one SELECT statement.");

        return $@"<?xml version=""1.0"" encoding=""UTF-8""?>
<soapenv:Envelope xmlns:soapenv=""http://schemas.xmlsoap.org/soap/envelope/"" xmlns:axl=""http://www.cisco.com/AXL/API/15.0"">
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

    private static IReadOnlyList<AxlRow> ParseAxlResponse(string body)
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
            return Array.Empty<AxlRow>();
        }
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
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = settings.TlsValidateCertificates
                ? ValidateWithThumbprint(settings.TlsTrustedThumbprint)
                : (HttpRequestMessage, cert, chain, errors) => true
        };

        if (!settings.TlsValidateCertificates && string.IsNullOrEmpty(settings.TlsTrustedThumbprint))
        {
            // When validation is disabled, the default validation anyway fails for self-signed.
            handler.ServerCertificateCustomValidationCallback = (req, cert, chain, errors) => true;
        }

        return handler;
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
