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

    public PortalSettingsStore(string folder, Action<string>? log = null)
    {
        _path = System.IO.Path.Combine(folder, "settings.json");
        _log = log;
        _current = Load(out var problem);
        Problem = problem;
        if (problem is not null) _log?.Invoke(problem);
    }

    /// <summary>A copy: callers cannot change the live settings by accident.</summary>
    public PortalSettings Current
    {
        get { lock (_gate) return _current.Clone(); }
    }

    public string Path => _path;

    /// <summary>Null when the file loaded cleanly. Bootstrap-only access is used while it is set.</summary>
    public string? Problem { get; }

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

    private PortalSettings Load(out string? problem)
    {
        problem = null;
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

        return loaded;
    }
}
