using System.Text.Json;

namespace Nova.Portal;

/// <summary>
/// Reads and writes settings.json. Writes go to a temporary file first, so a crash or a full
/// disk never leaves a half-written file behind. A broken file never opens access: it falls
/// back to bootstrap-only (no allowed groups, no emergency SID) and records the problem.
/// </summary>
public sealed class PortalSettingsStore
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly string _path;
    private readonly Action<string>? _log;
    private PortalSettings _current;
    private string? _eccProblem;
    private string? _cdrProblem;

    public PortalSettingsStore(string folder, Action<string>? log = null)
    {
        _path = System.IO.Path.Combine(folder, "settings.json");
        _log = log;
        _current = Load(out var problem, out var eccProblem, out var cdrProblem);
        Problem = problem;
        _eccProblem = eccProblem;
        _cdrProblem = cdrProblem;
        if (problem is not null) _log?.Invoke(problem);
        if (eccProblem is not null) _log?.Invoke("ECC disabled: " + eccProblem);
        if (cdrProblem is not null) _log?.Invoke("CDR disabled: " + cdrProblem);
    }

    /// <summary>A copy: callers cannot change the live settings by accident.</summary>
    public PortalSettings Current
    {
        get { lock (_gate) return _current.Clone(); }
    }

    public string Path => _path;

    /// <summary>Null when the file loaded cleanly. Bootstrap-only access is used while it is set.</summary>
    public string? Problem { get; }

    /// <summary>Null when EccBaseUrl is usable; otherwise the ECC feature is disabled and the message is logged.</summary>
    public string? EccProblem => _eccProblem;

    /// <summary>True when the ECC feature is disabled due to a bad EccBaseUrl.</summary>
    public bool EccDisabled => _eccProblem is not null;

    /// <summary>Null when CdrBaseUrl is usable; otherwise the CDR feature is disabled and the message is logged.</summary>
    public string? CdrProblem => _cdrProblem;

    /// <summary>True when the CDR feature is disabled due to a bad CdrBaseUrl.</summary>
    public bool CdrDisabled => _cdrProblem is not null;

    public void Save(PortalSettings settings)
    {
        lock (_gate)
        {
            ValidateOrThrow(settings);
            Write(settings);
        }
    }

    public void Update(Action<PortalSettings> change)
    {
        lock (_gate)
        {
            var next = _current.Clone();
            change(next);
            ValidateOrThrow(next);
            Write(next);
        }
    }

    private void Write(PortalSettings settings)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
        File.Move(temp, _path, overwrite: true);
        _current = settings.Clone();
        _eccProblem = ValidateEccBaseUrl(settings.EccBaseUrl, out _) is string err ? err : null;
        _cdrProblem = ValidateCdrBaseUrl(settings.CdrBaseUrl, out _) is string cdrErr ? cdrErr : null;
    }

    private static void ValidateOrThrow(PortalSettings settings)
    {
        if (Validate(settings) is string problem) throw new InvalidDataException(problem);
    }

    /// <summary>Null when the settings are usable, otherwise a message for the owner.</summary>
    public static string? Validate(PortalSettings settings)
    {
        settings.AllowedDomainGroups ??= new List<GroupEntry>();
        settings.ListenAddress ??= "";
        settings.CertificateThumbprint ??= "";
        settings.EmergencyGroupName ??= "";
        settings.EmergencyGroupSid ??= "";

        if (settings.Port is < 1 or > 65535) return "The port must be between 1 and 65535.";
        if (settings.ListenAddress.Length > PortalLimits.MaxNameLength) return "The listen address is too long.";
        if (settings.EmergencyGroupName.Length > PortalLimits.MaxNameLength) return "The emergency group name is too long.";
        if (settings.EmergencyGroupSid.Length > 0 && !SidFormat.IsValid(settings.EmergencyGroupSid))
            return "The emergency group SID is not valid.";
        if (settings.AllowedDomainGroups.Count > PortalLimits.MaxGroups)
            return $"At most {PortalLimits.MaxGroups} allowed groups are supported.";

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in settings.AllowedDomainGroups)
        {
            if (group is null) return "An allowed group entry is missing.";
            if (string.IsNullOrWhiteSpace(group.Name)) return "An allowed group has no name.";
            if (group.Name.Length > PortalLimits.MaxNameLength) return "A group name is too long.";
            if (!SidFormat.IsValid(group.Sid)) return $"The SID for '{group.Name}' is not valid.";
            if (!seen.Add(group.Sid)) return $"The group '{group.Name}' is in the list twice.";
        }

        return null;
    }

    private PortalSettings Load(out string? problem, out string? eccProblem, out string? cdrProblem)
    {
        problem = null;
        eccProblem = null;
        cdrProblem = null;
        if (!File.Exists(_path)) return new PortalSettings();

        PortalSettings? loaded;
        try
        {
            loaded = JsonSerializer.Deserialize<PortalSettings>(File.ReadAllText(_path), Json);
        }
        catch (JsonException e)
        {
            problem = $"settings.json is not valid JSON: {e.Message} Bootstrap-only access is used until it is fixed.";
            return new PortalSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"settings.json could not be read: {e.Message} Bootstrap-only access is used until it is fixed.";
            return new PortalSettings();
        }

        if (loaded is null)
        {
            problem = "settings.json is empty. Bootstrap-only access is used until it is fixed.";
            return new PortalSettings();
        }

        if (Validate(loaded) is string invalid)
        {
            problem = $"settings.json is not valid: {invalid} Bootstrap-only access is used until it is fixed.";
            return new PortalSettings();
        }

        // EccBaseUrl and CdrBaseUrl are validated separately: a bad value disables only that feature.
        if (ValidateEccBaseUrl(loaded.EccBaseUrl, out _) is string eccInvalid)
        {
            eccProblem = eccInvalid;
        }
        if (ValidateCdrBaseUrl(loaded.CdrBaseUrl, out _) is string cdrInvalid)
        {
            cdrProblem = cdrInvalid;
        }

        return loaded;
    }

    public static string? ValidateEccBaseUrl(string? value, out string? normalized) =>
        ValidateLoopbackHttpUrl(value, "ECC", out normalized);

    public static string? ValidateCdrBaseUrl(string? value, out string? normalized) =>
        ValidateLoopbackHttpUrl(value, "CDR", out normalized);

    private static string? ValidateLoopbackHttpUrl(string? value, string label, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value)) return $"The {label} base URL is required.";
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
            return $"The {label} base URL is not a valid URL.";
        if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase))
            return $"The {label} base URL must use http.";
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return $"The {label} base URL must not contain user info.";
        if (!IsLoopbackHost(uri.Host))
            return $"The {label} base URL host must be loopback (127.0.0.1, ::1, or localhost).";
        var port = uri.Port;
        if (port < 1 || port > 65535)
            return $"The {label} base URL port must be between 1 and 65535.";

        var builder = new UriBuilder(uri) { Path = string.Empty, Query = string.Empty };
        normalized = builder.Uri.ToString().TrimEnd('/');
        return null;
    }

    public static bool IsLoopbackHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(host, "127.0.0.1", StringComparison.Ordinal)) return true;
        if (string.Equals(host, "::1", StringComparison.Ordinal)) return true;
        return false;
    }
}
