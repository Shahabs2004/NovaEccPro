using System.Text.Json;
using System.Text.Json.Serialization;
using NovaCdr.Core.Numbering;
using NovaCdr.Core.Time;
using NovaSuite;

namespace NovaCdr;

/// <summary>
/// What an administrator can configure. Nothing here is specific to one organisation: numbering
/// lists start empty, the time zone is UTC and the calendar Gregorian until they are changed.
/// </summary>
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
    public SecuritySettings Security { get; set; } = new();

    /// <summary>The SQL connection string, protected for this machine. Never stored in clear.</summary>
    public string ConnectionStringProtected { get; set; } = "";

    /// <summary>Salted PBKDF2 hash of the admin password. Empty until setup has run.</summary>
    public string PasswordHash { get; set; } = "";

    [JsonIgnore]
    public bool IsSetUp => PasswordHash.Length > 0;

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(
        JsonSerializer.Serialize(this, SettingsStore.Json), SettingsStore.Json)!;
}

/// <summary>Values that control access to this service.</summary>
public sealed class SecuritySettings
{
    /// <summary>SHA-256 (hex) of the portal key. Empty means no portal key is configured.</summary>
    public string PortalKeyHash { get; set; } = string.Empty;
}

/// <summary>How to reach the CUCM AXL service that supplies names. The password is stored protected, never in clear.</summary>
public sealed class AxlConfig
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 8443;
    public string Version { get; set; } = "15.0";
    public string User { get; set; } = "";
    public string PasswordProtected { get; set; } = "";
    public string TrustedThumbprint { get; set; } = "";

    /// <summary>Minutes between automatic syncs; 0 means only when "Sync now" is pressed.</summary>
    public int SyncMinutes { get; set; }
}

/// <summary>Protects a secret so it can only be read back on this machine.</summary>
public interface ISecretProtector
{
    string Protect(string plain);
    string Unprotect(string protectedText);
}

/// <summary>Values from shared suite.json that may prefill the setup form. Never saved on their own.</summary>
public sealed record SuiteSuggestion(
    string Server,
    string Database,
    bool Encrypt,
    bool TrustServerCertificate,
    string SourcePath);

/// <summary>
/// Reads and writes settings.json and hands out consistent snapshots. Writes go to a temporary
/// file first, so a crash or a full disk never leaves a half-written file behind.
/// </summary>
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

    public SettingsStore(string path, ISecretProtector protector)
    {
        _path = path;
        Protector = protector;
        _dataFolder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var settingsExist = File.Exists(_path);
        _current = Load();
        if (!settingsExist) SuiteSuggestion = ReadSuiteSuggestion();
    }

    public ISecretProtector Protector { get; }

    /// <summary>Prefill values from suite.json, only while settings.json does not exist. Null when not used.</summary>
    public SuiteSuggestion? SuiteSuggestion { get; }

    /// <summary>A copy: callers cannot change the live settings by accident.</summary>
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
            catch (Exception) { return ""; } // protected on another machine or damaged
        }
    }

    public void Update(Action<AppSettings> change)
    {
        lock (_gate)
        {
            var next = _current.Clone();
            change(next);
            Fill(next);
            Directory.CreateDirectory(_dataFolder);

            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(next, Json));
            File.Move(temp, _path, overwrite: true);
            _current = next;
        }
    }

    private AppSettings Load()
    {
        AppSettings loaded;
        if (File.Exists(_path))
        {
            try { loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Json) ?? new AppSettings(); }
            catch (JsonException e)
            {
                throw new InvalidDataException($"{_path} is not valid JSON: {e.Message}. Fix or delete it.", e);
            }
        }
        else loaded = new AppSettings();

        Fill(loaded);
        return loaded;
    }

    /// <summary>Reads suite.json as a suggestion only. Null when the file is missing, invalid, has secret keys or has no CDR keys.</summary>
    private static SuiteSuggestion? ReadSuiteSuggestion()
    {
        var result = SuiteSettingsReader.Load();
        if (!result.FileExists || !result.IsValid || result.Settings is null || result.SecretKeysIgnored.Count > 0)
            return null;

        var suite = result.Settings;
        var present = result.PresentKeys;
        var hasAny = present.Contains("sqlServer") || present.Contains("cdrDatabase")
            || present.Contains("encrypt") || present.Contains("trustServerCertificate");
        if (!hasAny) return null;

        var server = present.Contains("sqlServer") && !string.IsNullOrWhiteSpace(suite.SqlServer) ? suite.SqlServer! : "";
        var database = present.Contains("cdrDatabase") ? suite.CdrDatabase : "NovaCdr";
        var encrypt = present.Contains("encrypt") ? suite.Encrypt : true;
        var trust = present.Contains("trustServerCertificate") && suite.TrustServerCertificate;
        return new SuiteSuggestion(server, database, encrypt, trust, result.Path);
    }

    /// <summary>Folders default to sub-folders of the data folder, so a fresh install needs no editing.</summary>
    private void Fill(AppSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.IncomingFolder)) s.IncomingFolder = Path.Combine(_dataFolder, "Incoming");
        if (string.IsNullOrWhiteSpace(s.ArchiveFolder)) s.ArchiveFolder = Path.Combine(_dataFolder, "Archive");
        if (string.IsNullOrWhiteSpace(s.FailedFolder)) s.FailedFolder = Path.Combine(_dataFolder, "Failed");
        s.Numbering ??= new NumberingSettings();
        s.Axl ??= new AxlConfig();
        s.Security ??= new SecuritySettings();
        s.Security.PortalKeyHash ??= string.Empty;
        if (s.Port is < 1 or > 65535) s.Port = 8090;
    }
}
