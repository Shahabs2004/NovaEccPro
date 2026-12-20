using System.Text.Json;

namespace NovaSuite;

/// <summary>Non-secret settings shared by the NOVA suite, read from suite.json.</summary>
public sealed class SuiteSettings
{
    /// <summary>SQL Server host, host\instance or host,port. Null when not set.</summary>
    public string? SqlServer { get; init; }

    /// <summary>Database name used by the IVR engine. Defaults to NovaIvr.</summary>
    public string IvrDatabase { get; init; } = "NovaIvr";

    /// <summary>Database name used by NovaEccPro. Defaults to PhoneBook.</summary>
    public string EccDatabase { get; init; } = "PhoneBook";

    /// <summary>Database name used by NovaCdr. Defaults to NovaCdr.</summary>
    public string CdrDatabase { get; init; } = "NovaCdr";

    /// <summary>Whether the connection string asks SQL Server to encrypt traffic. Defaults to true.</summary>
    public bool Encrypt { get; init; } = true;

    /// <summary>Whether the connection string trusts the server certificate. Defaults to false.</summary>
    public bool TrustServerCertificate { get; init; } = false;
}

/// <summary>The outcome of reading one suite.json file.</summary>
public sealed class SuiteLoadResult
{
    /// <summary>Absolute path of the file that was read.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>True when the file exists on disk.</summary>
    public bool FileExists { get; init; }

    /// <summary>True when the file is missing or parses cleanly. False on invalid JSON or wrong types.</summary>
    public bool IsValid { get; init; } = true;

    /// <summary>The parsed settings, or defaults when the file is missing. Null only when invalid.</summary>
    public SuiteSettings? Settings { get; init; }

    /// <summary>Problem description when IsValid is false. Never contains a secret value.</summary>
    public string? Error { get; init; }

    /// <summary>Names of keys that looked like secrets and were ignored. Values are never stored.</summary>
    public IReadOnlyList<string> SecretKeysIgnored { get; init; } = Array.Empty<string>();

    /// <summary>Known keys that were present and valid in the file. Empty when the file is missing or invalid.</summary>
    public IReadOnlySet<string> PresentKeys { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Reads the shared, non-secret suite settings from suite.json.</summary>
public static class SuiteSettingsReader
{
    private static readonly string[] SecretKeyHints = { "password", "pwd", "secret", "connectionstring" };

    /// <summary>Resolves the suite folder: an explicit override, then NOVASUITE_DIR, then %ProgramData%\NovaSuite.</summary>
    public static string GetSuiteDirectory(string? overrideDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return overrideDirectory!;
        }

        var fromEnv = Environment.GetEnvironmentVariable("NOVASUITE_DIR");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv!.Trim();
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "NovaSuite");
    }

    /// <summary>Full path of suite.json in the resolved folder.</summary>
    public static string GetSuiteFilePath(string? overrideDirectory = null)
        => Path.Combine(GetSuiteDirectory(overrideDirectory), "suite.json");

    /// <summary>Reads suite.json. Never throws; problems are reported in the result.</summary>
    public static SuiteLoadResult Load(string? overrideDirectory = null)
    {
        var directory = GetSuiteDirectory(overrideDirectory);
        var path = Path.Combine(directory, "suite.json");

        if (!File.Exists(path))
        {
            return new SuiteLoadResult
            {
                Path = path,
                FileExists = false,
                IsValid = true,
                Settings = new SuiteSettings(),
                SecretKeysIgnored = Array.Empty<string>(),
            };
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SuiteLoadResult
            {
                Path = path,
                FileExists = true,
                IsValid = false,
                Error = $"cannot be read: {ex.Message}",
            };
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            return new SuiteLoadResult
            {
                Path = path,
                FileExists = true,
                IsValid = false,
                Error = $"invalid JSON: {ex.Message}",
            };
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new SuiteLoadResult
                {
                    Path = path,
                    FileExists = true,
                    IsValid = false,
                    Error = "root must be a JSON object",
                };
            }

            var secretKeys = new List<string>();
            var presentKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? sqlServer = null;
            string ivrDatabase = "NovaIvr";
            string eccDatabase = "PhoneBook";
            string cdrDatabase = "NovaCdr";
            var encrypt = true;
            var trust = false;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                var name = property.Name;
                if (IsSecretLike(name))
                {
                    secretKeys.Add(name);
                    continue;
                }

                if (string.Equals(name, "sqlServer", StringComparison.OrdinalIgnoreCase))
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        return Invalid(path, $"property 'sqlServer' must be a string");
                    }
                    sqlServer = property.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(sqlServer) && ValidateValue("sqlServer", sqlServer!, out var sqlError))
                    {
                        return Invalid(path, sqlError!);
                    }
                    presentKeys.Add(name);
                }
                else if (string.Equals(name, "ivrDatabase", StringComparison.OrdinalIgnoreCase))
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        return Invalid(path, $"property 'ivrDatabase' must be a string");
                    }
                    var v = property.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(v))
                    {
                        if (ValidateValue("ivrDatabase", v!, out var dbError))
                        {
                            return Invalid(path, dbError!);
                        }
                        ivrDatabase = v!;
                    }
                    presentKeys.Add(name);
                }
                else if (string.Equals(name, "eccDatabase", StringComparison.OrdinalIgnoreCase))
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        return Invalid(path, $"property 'eccDatabase' must be a string");
                    }
                    var v = property.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(v))
                    {
                        if (ValidateValue("eccDatabase", v!, out var dbError))
                        {
                            return Invalid(path, dbError!);
                        }
                        eccDatabase = v!;
                    }
                    presentKeys.Add(name);
                }
                else if (string.Equals(name, "cdrDatabase", StringComparison.OrdinalIgnoreCase))
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        return Invalid(path, $"property 'cdrDatabase' must be a string");
                    }
                    var v = property.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(v))
                    {
                        if (ValidateValue("cdrDatabase", v!, out var dbError))
                        {
                            return Invalid(path, dbError!);
                        }
                        cdrDatabase = v!;
                    }
                    presentKeys.Add(name);
                }
                else if (string.Equals(name, "encrypt", StringComparison.OrdinalIgnoreCase))
                {
                    if (property.Value.ValueKind != JsonValueKind.True && property.Value.ValueKind != JsonValueKind.False)
                    {
                        return Invalid(path, $"property 'encrypt' must be a boolean");
                    }
                    encrypt = property.Value.GetBoolean();
                    presentKeys.Add(name);
                }
                else if (string.Equals(name, "trustServerCertificate", StringComparison.OrdinalIgnoreCase))
                {
                    if (property.Value.ValueKind != JsonValueKind.True && property.Value.ValueKind != JsonValueKind.False)
                    {
                        return Invalid(path, $"property 'trustServerCertificate' must be a boolean");
                    }
                    trust = property.Value.GetBoolean();
                    presentKeys.Add(name);
                }
                // unknown keys ignored
            }

            // If sqlServer provided but blank, treat as not set
            if (sqlServer is { } s2 && string.IsNullOrWhiteSpace(s2))
            {
                sqlServer = null;
            }

            var settings = new SuiteSettings
            {
                SqlServer = sqlServer,
                IvrDatabase = ivrDatabase,
                EccDatabase = eccDatabase,
                CdrDatabase = cdrDatabase,
                Encrypt = encrypt,
                TrustServerCertificate = trust,
            };

            return new SuiteLoadResult
            {
                Path = path,
                FileExists = true,
                IsValid = true,
                Settings = settings,
                SecretKeysIgnored = secretKeys,
                PresentKeys = presentKeys,
            };
        }
    }

    /// <summary>
    /// Rejects values that could change the meaning of the connection string or break the file.
    /// The error names the key only; it never includes the value.
    /// </summary>
    private static bool ValidateValue(string key, string value, out string? error)
    {
        if (value.Length > 128)
        {
            error = $"property '{key}' must be 128 characters or fewer";
            return true;
        }

        foreach (var c in value)
        {
            if (c is ';' or '=' or '\'' or '"' || char.IsControl(c))
            {
                error = $"property '{key}' contains a character that is not allowed";
                return true;
            }
        }

        error = null;
        return false;
    }

    private static bool IsSecretLike(string name)
    {
        var lower = name.ToLowerInvariant();
        foreach (var hint in SecretKeyHints)
        {
            if (lower.Contains(hint))
            {
                return true;
            }
        }
        return false;
    }

    private static SuiteLoadResult Invalid(string path, string error)
        => new SuiteLoadResult
        {
            Path = path,
            FileExists = true,
            IsValid = false,
            Error = error,
            SecretKeysIgnored = Array.Empty<string>(),
        };
}
