namespace NovaEccPro;

public sealed class AppSettings
{
    public string Mode { get; set; } = "SQL";
    public bool LogRequests { get; set; }
    public SqlSettings Sql { get; set; } = new();
    public HttpSettings Http { get; set; } = new();
    public LookupSettings Lookup { get; set; } = new();
    public SecuritySettings Security { get; set; } = new();
    public RoutingSettings Routing { get; set; } = new();
    public TestModeSettings TestMode { get; set; } = new();
    public RegistrationSettings Registration { get; set; } = new();
    public CucmSettings Cucm { get; set; } = new();
}

public sealed class SqlSettings
{
    public string Server { get; set; } = "localhost";
    public string Database { get; set; } = "PhoneBook";
    public bool IntegratedSecurity { get; set; } = true;
    public string User { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool Encrypt { get; set; }
    public bool TrustServerCertificate { get; set; } = true;
    public int ConnectTimeoutSeconds { get; set; } = 5;
}

public sealed class HttpSettings
{
    public int Port { get; set; } = 8080;
    public string BindAddress { get; set; } = "0.0.0.0";
    public string EccPath { get; set; } = "/ecc";
}

public sealed class LookupSettings
{
    public string Query { get; set; } = "SELECT TOP (1) PhoneName FROM dbo.PhoneBook WHERE CallerNumber = @number";
    public int CacheSeconds { get; set; } = 60;
    public int CommandTimeoutSeconds { get; set; } = 5;
    public string CountryCode { get; set; } = "98";
    public string TrunkPrefix { get; set; } = "0";
    public string InternationalPrefix { get; set; } = "00";
}

public sealed class SecuritySettings
{
    public string ApiKey { get; set; } = string.Empty;
    public string DashboardToken { get; set; } = string.Empty;
    public string AllowedIpPatterns { get; set; } = string.Empty;

    /// <summary>PBKDF2 hash of the dashboard password; empty means the built-in default.</summary>
    public string DashboardPasswordHash { get; set; } = string.Empty;

    /// <summary>SHA-256 (hex) of the portal key. Empty means no portal key is configured.</summary>
    public string PortalKeyHash { get; set; } = string.Empty;
}

public sealed class RoutingSettings
{
    public string DefaultDecision { get; set; } = "Permit";
    public bool ModifyCallingName { get; set; } = true;
}

public sealed class TestModeSettings
{
    public string CallerId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = "NOVA ECC Pro";
}

public sealed class RegistrationSettings
{
    public string Code { get; set; } = string.Empty;
}