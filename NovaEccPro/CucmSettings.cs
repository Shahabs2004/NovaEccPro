namespace NovaEccPro;

/// <summary>CUCM directory integration settings (AXL + UDS).</summary>
public sealed class CucmSettings
{
    public bool AxlEnabled { get; set; }
    public string AxlHost { get; set; } = string.Empty;
    public int AxlPort { get; set; } = 8443;
    public string AxlVersion { get; set; } = "15.0";
    public string AxlUser { get; set; } = string.Empty;
    public string AxlPassword { get; set; } = string.Empty;
    public int AxlTimeoutSeconds { get; set; } = 10;
    public string AxlQuery { get; set; } = AxlDefaultQuery;
    public int AxlRefreshSeconds { get; set; } = 300;

    public bool UdsEnabled { get; set; }
    public string UdsHost { get; set; } = string.Empty;
    public int UdsPort { get; set; } = 8443;
    public string UdsUser { get; set; } = string.Empty;
    public string UdsPassword { get; set; } = string.Empty;
    public int UdsTimeoutSeconds { get; set; } = 30;

    public bool TlsValidateCertificates { get; set; } = true;
    public string TlsTrustedThumbprint { get; set; } = string.Empty;

    /// <summary>Source priority for called-name resolution. First listed source that returns a name wins.</summary>
    public string SourcePriority { get; set; } = "PhoneBook,Axl,Uds";

    /// <summary>Name field priority within a source. First non-empty field wins.</summary>
    public string NameFieldPriority { get; set; } = "FirstLast,AlertingName,Display,Description";

    /// <summary>Name format. {FirstName} and {LastName} are replaced; other text is kept as-is.
    /// When the format is empty or only whitespace, the first non-empty name field is used directly.</summary>
    public string NameFormat { get; set; } = "{FirstName} {LastName}";

    public int CacheSeconds { get; set; } = 300;
    public int NegativeCacheSeconds { get; set; } = 60;

    /// <summary>DID-to-extension mappings, e.g. "7132921400" -> "400". Normalized on both sides.</summary>
    public string DidMappings { get; set; } = string.Empty;

    /// <summary>When on, AXL/UDS names resolved for the called number are sent to phones as the caller name
    /// (only from cache, never during the CUCM request). Off by default.</summary>
    public bool SendCalledNameToPhone { get; set; }

    /// <summary>Regex to clean resolved names. Applied after name field priority.
    /// Default: empty (no cleanup). Example: \"\\s*@.*$\" turns \"Sadeghi @ IT(400)\" into \"Sadeghi\".</summary>
    public string NameCleanupRegex { get; set; } = string.Empty;

    /// <summary>Replacement for NameCleanupRegex. Default: empty string.</summary>
    public string NameCleanupReplacement { get; set; } = string.Empty;

    public static string AxlDefaultQuery = @"SELECT n.dnorpattern, n.alertingname, n.alertingnameascii, n.description,
       m.display, m.displayascii, m.label, e.firstname, e.lastname
FROM numplan n
LEFT OUTER JOIN devicenumplanmap m ON m.fknumplan = n.pkid
LEFT OUTER JOIN endusernumplanmap um ON um.fknumplan = n.pkid
LEFT OUTER JOIN enduser e ON e.pkid = um.fkenduser
WHERE n.tkpatternusage = 2";
}
