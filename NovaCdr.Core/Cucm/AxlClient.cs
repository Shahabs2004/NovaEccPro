using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NovaCdr.Core.Data;

namespace NovaCdr.Core.Cucm;

public sealed record AxlSettings(
    string Host, int Port = 8443, string Version = "15.0", string User = "", string Password = "", string TrustedThumbprint = "");

public sealed record AxlDirectoryRow(
    string Dn, string AlertingName, string Description, string Display, string Label,
    string FirstName, string LastName, bool HasDevice, string ForwardAll);

/// <summary>A problem talking to CUCM, worded so it can be shown to the administrator. Never holds the password.</summary>
public sealed class AxlException : Exception
{
    public AxlException(string message) : base(message) { }
}

public static class AxlRequest
{
    /// <summary>
    /// One row per number and device or user link. The table and column names are those of the CUCM database
    /// schema and have not been run against a real cluster yet; if CUCM refuses it, this is the only thing to change.
    /// </summary>
    public const string DirectorySql =
        "SELECT n.dnorpattern, n.alertingname, n.description, m.display, m.label, e.firstname, e.lastname, " +
        "CASE WHEN m.fkdevice IS NULL THEN 0 ELSE 1 END AS hasdevice, c.cfadestination " +
        "FROM numplan n " +
        "LEFT JOIN devicenumplanmap m ON m.fknumplan = n.pkid " +
        "LEFT JOIN endusernumplanmap um ON um.fknumplan = n.pkid " +
        "LEFT JOIN enduser e ON e.pkid = um.fkenduser " +
        "LEFT JOIN callforwarddynamic c ON c.fknumplan = n.pkid " +
        "WHERE n.tkpatternusage = 2";

    private static readonly Regex VersionShape = new(@"^\d{1,2}(\.\d{1,2})?$", RegexOptions.Compiled);

    public static bool IsValidVersion(string? version) => version is not null && VersionShape.IsMatch(version);

    public static string Build(string version, string sql)
    {
        if (!IsValidVersion(version)) throw new AxlException("The AXL version must look like 15.0.");

        XNamespace soap = "http://schemas.xmlsoap.org/soap/envelope/";
        XNamespace axl = "http://www.cisco.com/AXL/API/" + version;
        var envelope = new XElement(soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "soapenv", soap),
            new XAttribute(XNamespace.Xmlns + "ns", axl),
            new XElement(soap + "Header"),
            new XElement(soap + "Body",
                new XElement(axl + "executeSQLQuery", new XElement("sql", sql))));
        return envelope.ToString(SaveOptions.DisableFormatting);
    }
}

public static class AxlResponse
{
    public static IReadOnlyList<AxlDirectoryRow> Parse(string xml)
    {
        var doc = Load(xml);
        if (FaultOf(doc) is { } fault) throw new AxlException(fault);

        var rows = new List<AxlDirectoryRow>();
        foreach (var row in doc.Descendants().Where(e => e.Name.LocalName == "row"))
        {
            string Get(string name) =>
                (row.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? "").Trim();

            rows.Add(new AxlDirectoryRow(
                Get("dnorpattern"), Get("alertingname"), Get("description"), Get("display"), Get("label"),
                Get("firstname"), Get("lastname"),
                Get("hasdevice") is "1" or "t" or "true", Get("cfadestination")));
        }

        return rows;
    }

    /// <summary>The fault text of an AXL error answer, null when the answer is not a fault.</summary>
    public static string? FaultOf(string xml)
    {
        XDocument doc;
        try { doc = Load(xml); }
        catch (AxlException e) { return e.Message; }

        return FaultOf(doc);
    }

    private static string? FaultOf(XDocument doc)
    {
        var fault = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Fault");
        if (fault is null) return null;

        var text = fault.Descendants().FirstOrDefault(e => e.Name.LocalName == "axlmessage")?.Value
                   ?? fault.Descendants().FirstOrDefault(e => e.Name.LocalName == "faultstring")?.Value
                   ?? "CUCM reported an error.";
        return text.Trim();
    }

    private static XDocument Load(string xml)
    {
        try { return XDocument.Parse(xml); }
        catch (System.Xml.XmlException)
        {
            throw new AxlException("The server did not answer with AXL (the reply is not XML). Check the host and port.");
        }
    }
}

public sealed class AxlClient
{
    private readonly HttpMessageHandler? _handler;

    public AxlClient(HttpMessageHandler? handler = null) => _handler = handler;

    public async Task<IReadOnlyList<AxlDirectoryRow>> QueryDirectoryAsync(AxlSettings s, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.Host)) throw new AxlException("Enter the CUCM host name or address.");
        if (s.Port is < 1 or > 65535) throw new AxlException("The port must be between 1 and 65535.");
        if (string.IsNullOrWhiteSpace(s.User)) throw new AxlException("Enter the AXL user name.");

        var body = AxlRequest.Build(s.Version, AxlRequest.DirectorySql);
        var uri = new UriBuilder("https", s.Host.Trim(), s.Port, "/axl/").Uri;

        using var http = _handler is null ? new HttpClient(NewHandler(s.TrustedThumbprint)) : new HttpClient(_handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(120);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/xml")
        };
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"CUCM:DB ver={s.Version} executeSQLQuery\"");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(s.User + ":" + s.Password)));

        string answer;
        int status;
        try
        {
            using var response = await http.SendAsync(request, ct);
            status = (int)response.StatusCode;
            answer = await response.Content.ReadAsStringAsync(ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AxlException($"CUCM at {s.Host}:{s.Port} did not answer in time.");
        }
        catch (HttpRequestException e)
        {
            throw new AxlException($"Cannot connect to {s.Host}:{s.Port}: {Root(e).Message}");
        }

        if (status is 401 or 403)
            throw new AxlException("CUCM refused the AXL user name or password, or the user lacks the AXL API role.");

        if (status >= 400)
        {
            // AXL reports query problems as HTTP 500 with a fault in the body.
            var fault = AxlResponse.FaultOf(answer);
            throw new AxlException(fault ?? $"CUCM answered with HTTP {status.ToString(CultureInfo.InvariantCulture)}.");
        }

        return AxlResponse.Parse(answer);
    }

    public async Task<string> TestAsync(AxlSettings s, CancellationToken ct)
    {
        var rows = await QueryDirectoryAsync(s, ct);
        var numbers = rows.Select(r => r.Dn).Where(d => d.Length > 0).Distinct().Count();
        return $"Connected to {s.Host}. {numbers} directory numbers found.";
    }

    private static Exception Root(Exception e) => e.InnerException is null ? e : Root(e.InnerException);

    /// <summary>Normal certificate checks, or, when a thumbprint is set, a match on the server certificate's SHA-1 thumbprint only.</summary>
    private static HttpMessageHandler NewHandler(string thumbprint)
    {
        var handler = new HttpClientHandler();
        var wanted = NormalizeThumbprint(thumbprint);
        if (wanted.Length > 0)
        {
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null && NormalizeThumbprint(certificate.GetCertHashString()) == wanted;
        }

        return handler;
    }

    public static string NormalizeThumbprint(string? text) =>
        new string((text ?? "").Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
}
