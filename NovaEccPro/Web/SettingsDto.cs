namespace NovaEccPro.Web;

public sealed class SettingsDto
{
    public string Mode { get; set; } = "SQL";
    public bool LogRequests { get; set; }
    public SqlDto Sql { get; set; } = new();
    public HttpDto Http { get; set; } = new();
    public LookupDto Lookup { get; set; } = new();
    public SecurityDto Security { get; set; } = new();
    public RoutingDto Routing { get; set; } = new();
    public TestModeDto TestMode { get; set; } = new();
    public RegistrationDto Registration { get; set; } = new();

    public static SettingsDto From(AppSettings settings) => new()
    {
        Mode = settings.Mode,
        LogRequests = settings.LogRequests,
        Sql = new SqlDto
        {
            Server = settings.Sql.Server,
            Database = settings.Sql.Database,
            IntegratedSecurity = settings.Sql.IntegratedSecurity,
            User = settings.Sql.User,
            PasswordSet = !string.IsNullOrEmpty(settings.Sql.Password),
            Encrypt = settings.Sql.Encrypt,
            TrustServerCertificate = settings.Sql.TrustServerCertificate,
            ConnectTimeoutSeconds = settings.Sql.ConnectTimeoutSeconds
        },
        Http = new HttpDto
        {
            Port = settings.Http.Port,
            BindAddress = settings.Http.BindAddress,
            EccPath = settings.Http.EccPath
        },
        Lookup = new LookupDto
        {
            Query = settings.Lookup.Query,
            CacheSeconds = settings.Lookup.CacheSeconds,
            CommandTimeoutSeconds = settings.Lookup.CommandTimeoutSeconds,
            CountryCode = settings.Lookup.CountryCode,
            TrunkPrefix = settings.Lookup.TrunkPrefix,
            InternationalPrefix = settings.Lookup.InternationalPrefix
        },
        Security = new SecurityDto
        {
            ApiKey = settings.Security.ApiKey,
            DashboardToken = settings.Security.DashboardToken,
            AllowedIpPatterns = settings.Security.AllowedIpPatterns,
            DashboardPasswordSet = !string.IsNullOrEmpty(settings.Security.DashboardPasswordHash)
        },
        Routing = new RoutingDto
        {
            DefaultDecision = settings.Routing.DefaultDecision,
            ModifyCallingName = settings.Routing.ModifyCallingName
        },
        TestMode = new TestModeDto
        {
            CallerId = settings.TestMode.CallerId,
            DisplayName = settings.TestMode.DisplayName
        },
        Registration = new RegistrationDto
        {
            Code = settings.Registration.Code
        }
    };

    public bool Validate(out string error)
    {
        if (Http.Port is < 1 or > 65535) { error = "Port must be between 1 and 65535."; return false; }
        if (string.IsNullOrWhiteSpace(Http.BindAddress)) { error = "Bind address is required (use 0.0.0.0 for all interfaces)."; return false; }
        if (string.IsNullOrWhiteSpace(Http.EccPath) || !Http.EccPath.StartsWith('/')) { error = "Endpoint path must start with '/' (for example /ecc)."; return false; }
        if (string.IsNullOrWhiteSpace(Sql.Server)) { error = "SQL Server address is required."; return false; }
        if (string.IsNullOrWhiteSpace(Sql.Database)) { error = "Database name is required."; return false; }
        if (!Sql.IntegratedSecurity && string.IsNullOrWhiteSpace(Sql.User)) { error = "SQL login is required when Windows authentication is off."; return false; }
        if (Lookup.CacheSeconds < 0) { error = "Cache seconds cannot be negative."; return false; }
        if (Lookup.CommandTimeoutSeconds < 1) { error = "Command timeout must be at least 1 second."; return false; }
        if (!string.IsNullOrEmpty(Security.DashboardPassword) && Security.DashboardPassword.Length < 6)
        {
            error = "The dashboard password must be at least 6 characters.";
            return false;
        }

        if (Security.DashboardPassword?.Length > 128)
        {
            error = "The dashboard password must be 128 characters or fewer.";
            return false;
        }
        error = string.Empty;
        return true;
    }

    public AppSettings ApplyTo(AppSettings current)
    {
        var password = Sql.ClearPassword
            ? string.Empty
            : !string.IsNullOrEmpty(Sql.Password) ? Sql.Password : current.Sql.Password;

        var dashboardPasswordHash = Security.ClearDashboardPassword
            ? string.Empty
            : !string.IsNullOrEmpty(Security.DashboardPassword)
                ? DashboardAuth.HashPassword(Security.DashboardPassword)
                : current.Security.DashboardPasswordHash;

        return new AppSettings
        {
            Mode = string.Equals(Mode, "TEST", StringComparison.OrdinalIgnoreCase) ? "TEST" : "SQL",
            LogRequests = LogRequests,
            Sql = new SqlSettings
            {
                Server = Sql.Server.Trim(),
                Database = Sql.Database.Trim(),
                IntegratedSecurity = Sql.IntegratedSecurity,
                User = Sql.User?.Trim() ?? string.Empty,
                Password = password,
                Encrypt = Sql.Encrypt,
                TrustServerCertificate = Sql.TrustServerCertificate,
                ConnectTimeoutSeconds = Math.Clamp(Sql.ConnectTimeoutSeconds, 1, 120)
            },
            Http = new HttpSettings
            {
                Port = Http.Port,
                BindAddress = Http.BindAddress.Trim(),
                EccPath = Http.EccPath.Trim()
            },
            Lookup = new LookupSettings
            {
                Query = Lookup.Query?.Trim() ?? string.Empty,
                CacheSeconds = Math.Clamp(Lookup.CacheSeconds, 0, 86400),
                CommandTimeoutSeconds = Math.Clamp(Lookup.CommandTimeoutSeconds, 1, 300),
                CountryCode = (Lookup.CountryCode ?? string.Empty).Trim(),
                TrunkPrefix = (Lookup.TrunkPrefix ?? string.Empty).Trim(),
                InternationalPrefix = (Lookup.InternationalPrefix ?? string.Empty).Trim()
            },
            Security = new SecuritySettings
            {
                ApiKey = Security.ApiKey?.Trim() ?? string.Empty,
                DashboardToken = Security.DashboardToken?.Trim() ?? string.Empty,
                AllowedIpPatterns = Security.AllowedIpPatterns?.Trim() ?? string.Empty,
                DashboardPasswordHash = dashboardPasswordHash ?? string.Empty
            },
            Routing = new RoutingSettings
            {
                DefaultDecision = string.Equals(Routing.DefaultDecision, "Deny", StringComparison.OrdinalIgnoreCase) ? "Deny" : "Permit",
                ModifyCallingName = Routing.ModifyCallingName
            },
            TestMode = new TestModeSettings
            {
                CallerId = TestMode.CallerId?.Trim() ?? string.Empty,
                DisplayName = TestMode.DisplayName?.Trim() ?? string.Empty
            },
            Registration = new RegistrationSettings
            {
                Code = Registration.Code?.Trim() ?? string.Empty
            }
        };
    }

    public AppSettings ToSettings() => ApplyTo(new AppSettings());

    public sealed class SqlDto
    {
        public string Server { get; set; } = string.Empty;
        public string Database { get; set; } = string.Empty;
        public bool IntegratedSecurity { get; set; } = true;
        public string User { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public bool PasswordSet { get; set; }
        public bool ClearPassword { get; set; }
        public bool Encrypt { get; set; }
        public bool TrustServerCertificate { get; set; } = true;
        public int ConnectTimeoutSeconds { get; set; } = 5;
    }

    public sealed class HttpDto
    {
        public int Port { get; set; }
        public string BindAddress { get; set; } = "0.0.0.0";
        public string EccPath { get; set; } = "/ecc";
    }

    public sealed class LookupDto
    {
        public string Query { get; set; } = string.Empty;
        public int CacheSeconds { get; set; }
        public int CommandTimeoutSeconds { get; set; } = 5;
        public string CountryCode { get; set; } = "98";
        public string TrunkPrefix { get; set; } = "0";
        public string InternationalPrefix { get; set; } = "00";
    }

    public sealed class SecurityDto
    {
        public string ApiKey { get; set; } = string.Empty;
        public string DashboardToken { get; set; } = string.Empty;
        public string AllowedIpPatterns { get; set; } = string.Empty;

        /// <summary>Write-only: a new dashboard password. Blank keeps the saved one.</summary>
        public string DashboardPassword { get; set; } = string.Empty;

        /// <summary>True when a non-default password is saved. The hash never leaves the server.</summary>
        public bool DashboardPasswordSet { get; set; }

        public bool ClearDashboardPassword { get; set; }
    }

    public sealed class RoutingDto
    {
        public string DefaultDecision { get; set; } = "Permit";
        public bool ModifyCallingName { get; set; } = true;
    }

    public sealed class TestModeDto
    {
        public string CallerId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
    }

    public sealed class RegistrationDto
    {
        public string Code { get; set; } = string.Empty;
    }
}