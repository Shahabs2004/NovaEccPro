using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using NovaCdr.Core.Numbering;
using NovaCdr.Core.Time;
using NovaSuite;

namespace NovaCdr;

public sealed class AppSettings
{
    public int Port { get; set; } = 8090;
    public string IncomingFolder { get; set; } = "";
    public string ArchiveFolder { get; set; } = "";
    public string FailedFolder { get; set; } = "";
    public string TimeZoneId { get; set; } = "UTC";
    public CalendarKind Calendar { get; set; } = CalendarKind.Gregorian;
    public NumberingSettings Numbering { get; set; } = new();
    public AxlConfig Axl { get; set; } = new();

    public string ConnectionStringProtected { get; set; } = "";

    public string PasswordHash { get; set; } = "";

    [JsonIgnore]
    public bool IsSetUp => PasswordHash.Length > 0;

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(
        JsonSerializer.Serialize(this, SettingsStore.Json), SettingsStore.Json)!;
}

public sealed class AxlConfig
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 8443;
    public string Version { get; set; } = "15.0";
    public string User { get; set; } = "";
    public string PasswordProtected { get; set; } = "";
    public string TrustedThumbprint { get; set; } = "";

    public int SyncMinutes { get; set; }
}

public interface ISecretProtector
{
    string Protect(string plain);
    string Unprotect(string protectedText);
}

public sealed class SettingsStore
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _dataFolder;
    private AppSettings _current;

    public ISecretProtector Protector { get; }

    public string? SuiteDefaultsPath { get; }

    public SettingsStore(string path, ISecretProtector protector)
    {
        _path = path;
        Protector = protector;
        _dataFolder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var (settings, suitePath) = LoadWithSuite(path, protector, _dataFolder);
        _current = settings;
        SuiteDefaultsPath = suitePath;
    }

    public static SettingsStore Load()
    {
        var dataFolder = Environment.GetEnvironmentVariable("NOVACDR_DATA_DIR") is { Length: > 0 } custom
            ? custom.Trim()
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NovaCdr");

        Directory.CreateDirectory(dataFolder);
        var path = Path.Combine(dataFolder, "settings.json");
        var existed = File.Exists(path);

        var store = new SettingsStore(path, new DpapiProtector());
        if (!existed)
        {
            store.Save(store.Current);
        }

        return store;
    }

    public AppSettings Current
    {
        get { lock (_gate) return _current.Clone(); }
    }

    public string ConnectionString
    {
        get
        {
            var stored = Current.ConnectionStringProtected;
            if (stored.Length == 0) return "";
            try { return Protector.Unprotect(stored); }
            catch (Exception) { return ""; }
        }
    }

    public void Update(Action<AppSettings> change)
    {
        lock (_gate)
        {
            var next = _current.Clone();
            change(next);
            Fill(next, _dataFolder);
            Directory.CreateDirectory(_dataFolder);

            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(next, Json));
            File.Move(temp, _path, overwrite: true);
            _current = next;
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            var live = Clone(settings);
            _current = live;

            Directory.CreateDirectory(_dataFolder);
            File.WriteAllText(_path, JsonSerializer.Serialize(live, Json));
        }
    }

    private static AppSettings Clone(AppSettings settings) =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings, Json), Json) ?? new AppSettings();

    private static (AppSettings settings, string? suitePath) LoadWithSuite(string path, ISecretProtector protector, string dataFolder)
    {
        AppSettings loaded;
        string? suitePath = null;

        if (File.Exists(path))
        {
            try { loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings(); }
            catch (JsonException e)
            {
                throw new InvalidDataException($"{path} is not valid JSON: {e.Message}. Fix or delete it.", e);
            }
        }
        else
        {
            loaded = new AppSettings();
            var suiteResult = SuiteSettingsReader.Load();
            if (suiteResult.FileExists && suiteResult.IsValid && suiteResult.Settings is not null
                && suiteResult.SecretKeysIgnored.Count == 0)
            {
                if (ApplySuiteDefaults(loaded, suiteResult, out var suggested))
                {
                    if (!string.IsNullOrEmpty(suggested))
                    {
                        loaded.ConnectionStringProtected = protector.Protect(suggested!);
                    }
                    suitePath = suiteResult.Path;
                }
            }
        }

        Fill(loaded, dataFolder);
        return (loaded, suitePath);
    }

    private static bool ApplySuiteDefaults(AppSettings settings, SuiteLoadResult suiteResult, out string? suggestedConnectionString)
    {
        suggestedConnectionString = null;
        var suite = suiteResult.Settings!;
        var present = suiteResult.PresentKeys;
        var applied = false;

        string? server = null;
        if (present.Contains("sqlServer"))
        {
            if (!string.IsNullOrWhiteSpace(suite.SqlServer)) server = suite.SqlServer;
            applied = true;
        }

        var database = "NovaCdr";
        if (present.Contains("cdrDatabase"))
        {
            if (!string.IsNullOrWhiteSpace(suite.CdrDatabase)) database = suite.CdrDatabase;
            applied = true;
        }

        var encrypt = true;
        if (present.Contains("encrypt"))
        {
            encrypt = suite.Encrypt;
            applied = true;
        }

        var trust = false;
        if (present.Contains("trustServerCertificate"))
        {
            trust = suite.TrustServerCertificate;
            applied = true;
        }

        if (!applied) return false;

        var builder = new SqlConnectionStringBuilder
        {
            DataSource = server ?? string.Empty,
            InitialCatalog = database,
            IntegratedSecurity = true,
            Encrypt = encrypt,
            TrustServerCertificate = trust,
        };

        suggestedConnectionString = builder.ConnectionString
            .Replace("Data Source=", "Server=", StringComparison.Ordinal)
            .Replace("Initial Catalog=", "Database=", StringComparison.Ordinal)
            .Replace("Trust Server Certificate=", "TrustServerCertificate=", StringComparison.Ordinal);

        return true;
    }

    private static void Fill(AppSettings s, string dataFolder)
    {
        if (string.IsNullOrWhiteSpace(s.IncomingFolder)) s.IncomingFolder = Path.Combine(dataFolder, "Incoming");
        if (string.IsNullOrWhiteSpace(s.ArchiveFolder)) s.ArchiveFolder = Path.Combine(dataFolder, "Archive");
        if (string.IsNullOrWhiteSpace(s.FailedFolder)) s.FailedFolder = Path.Combine(dataFolder, "Failed");
        s.Numbering ??= new NumberingSettings();
        s.Axl ??= new AxlConfig();
        if (s.Port is < 1 or > 65535) s.Port = 8090;
    }
}

