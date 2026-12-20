using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NovaSuite;

namespace NovaEccPro;

/// <summary>
/// Loads and saves %ProgramData%\NovaEccPro\settings.json.
/// The SQL password is protected with DPAPI (machine scope) so the same file works
/// for the interactive console run and for the LocalSystem service.
/// </summary>
public sealed class SettingsStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NovaEccPro::v1");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private AppSettings _current;

    public string? SuiteDefaultsPath { get; }

    internal SettingsStore(AppSettings settings, string? suiteDefaultsPath = null)
    {
        _current = settings;
        SuiteDefaultsPath = suiteDefaultsPath;
    }

    public AppSettings Current
    {
        get { lock (_gate) { return _current; } }
    }

    public static SettingsStore Load()
    {
        AppPaths.EnsureFolders();
        AppSettings settings;
        string? suiteDefaultsPath = null;

        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                settings = JsonSerializer.Deserialize<AppSettings>(
                               File.ReadAllText(AppPaths.SettingsFile), JsonOptions)
                           ?? new AppSettings();
                settings.Sql.Password = Unprotect(settings.Sql.Password);
                settings.Cucm.AxlPassword = Unprotect(settings.Cucm.AxlPassword);
                settings.Cucm.UdsPassword = Unprotect(settings.Cucm.UdsPassword);
            }
            else
            {
                settings = new AppSettings();
                var suiteResult = SuiteSettingsReader.Load();
                if (suiteResult.FileExists && suiteResult.IsValid && suiteResult.Settings is not null
                    && suiteResult.SecretKeysIgnored.Count == 0)
                {
                    if (ApplySuiteDefaults(settings, suiteResult))
                    {
                        suiteDefaultsPath = suiteResult.Path;
                    }
                }

                var fresh = new SettingsStore(settings, suiteDefaultsPath);
                fresh.Save(settings);
                return fresh;
            }
        }
        catch
        {
            settings = new AppSettings();
            suiteDefaultsPath = null;
        }

        return new SettingsStore(settings, suiteDefaultsPath);
    }

    private static bool ApplySuiteDefaults(AppSettings settings, SuiteLoadResult suiteResult)
    {
        var suite = suiteResult.Settings!;
        var present = suiteResult.PresentKeys;
        var applied = false;

        if (present.Contains("sqlServer") && !string.IsNullOrWhiteSpace(suite.SqlServer))
        {
            settings.Sql.Server = suite.SqlServer!;
            applied = true;
        }

        if (present.Contains("eccDatabase"))
        {
            settings.Sql.Database = suite.EccDatabase;
            applied = true;
        }

        if (present.Contains("encrypt"))
        {
            settings.Sql.Encrypt = suite.Encrypt;
            applied = true;
        }

        if (present.Contains("trustServerCertificate"))
        {
            settings.Sql.TrustServerCertificate = suite.TrustServerCertificate;
            applied = true;
        }

        return applied;
    }

    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            var live = Clone(settings);
            _current = live;

            var onDisk = Clone(settings);
            onDisk.Sql.Password = Protect(settings.Sql.Password);
            onDisk.Cucm.AxlPassword = Protect(settings.Cucm.AxlPassword);
            onDisk.Cucm.UdsPassword = Protect(settings.Cucm.UdsPassword);

            AppPaths.EnsureFolders();
            File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(onDisk, JsonOptions));
        }
    }

    private static AppSettings Clone(AppSettings settings) =>
        JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.Serialize(settings, JsonOptions), JsonOptions) ?? new AppSettings();

    private static string Protect(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        try
        {
            var bytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.LocalMachine);
            return "dpapi:" + Convert.ToBase64String(bytes);
        }
        catch
        {
            return "plain:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        }
    }

    private static string Unprotect(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        try
        {
            if (value.StartsWith("dpapi:", StringComparison.Ordinal))
            {
                var bytes = ProtectedData.Unprotect(
                    Convert.FromBase64String(value[6..]), Entropy, DataProtectionScope.LocalMachine);
                return Encoding.UTF8.GetString(bytes);
            }

            if (value.StartsWith("plain:", StringComparison.Ordinal))
                return Encoding.UTF8.GetString(Convert.FromBase64String(value[6..]));

            return value;
        }
        catch
        {
            return string.Empty;
        }
    }
}
