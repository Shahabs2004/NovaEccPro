namespace NovaIvr.Telephony;

/// <summary>One file of the audio folder, as the startup list shows it.</summary>
public sealed class PromptFileStatus
{
    public string Name { get; init; } = "";
    public bool IsValid { get; init; }
    public string Reason { get; init; } = "";
    public TimeSpan Duration { get; init; }
}

/// <summary>
/// The audio folder. Resolves a prompt name to a file, loads it through <see cref="WavPromptLoader"/>
/// and keeps the converted samples, so a call never reads the disk again for the same file.
/// A file that changed is read again for the next call.
/// </summary>
public sealed class PromptLibrary
{
    private readonly Dictionary<string, (DateTime LastWrite, long Length, PromptAudio Audio)> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly object _sync = new();

    public PromptLibrary(string audioFolder, int maxPromptSeconds)
    {
        Folder = Path.IsPathRooted(audioFolder)
            ? Path.GetFullPath(audioFolder)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, audioFolder));
        MaxPromptSeconds = maxPromptSeconds;
    }

    /// <summary>The audio folder. A relative name is taken from the program folder.</summary>
    public string Folder { get; }

    public int MaxPromptSeconds { get; }

    /// <summary>
    /// True when the name is a plain file name of the audio folder: no folder, no drive letter,
    /// no "..". A name that fails is never touched on disk.
    /// </summary>
    internal static bool IsValidFileName(string? name, out string? reason)
    {
        reason = null;
        if (string.IsNullOrWhiteSpace(name))
        {
            reason = "the name is empty";
            return false;
        }

        if (name.IndexOfAny(new[] { '/', '\\' }) >= 0)
        {
            reason = $"'{name}' contains a path separator. Give the file name only, for example greeting.wav.";
            return false;
        }

        if (name.Contains(':'))
        {
            reason = $"'{name}' contains a drive letter or a colon. Give the file name only, for example greeting.wav.";
            return false;
        }

        if (name.Contains(".."))
        {
            reason = $"'{name}' contains '..'. Give the file name only, for example greeting.wav.";
            return false;
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0)
        {
            reason = $"'{name}' contains a character that a file name cannot have.";
            return false;
        }

        return true;
    }

    /// <summary>The full path of a prompt. Throws <see cref="PromptAudioException"/> for an unsafe name.</summary>
    internal string ResolvePath(string fileName)
    {
        if (!IsValidFileName(fileName, out var reason))
        {
            throw new PromptAudioException(reason ?? $"'{fileName}' is not a valid prompt name.");
        }

        return Path.Combine(Folder, fileName);
    }

    /// <summary>
    /// The converted prompt. A changed file is read again; an unchanged file comes from memory.
    /// Any problem becomes a <see cref="PromptAudioException"/>: a prompt must never throw anything
    /// else, because a call must never end because of an audio file.
    /// </summary>
    internal PromptAudio Load(string fileName)
    {
        try
        {
            return LoadCore(fileName);
        }
        catch (PromptAudioException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PromptAudioException(
                $"the prompt '{fileName}' cannot be read: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private PromptAudio LoadCore(string fileName)
    {
        var path = ResolvePath(fileName);
        if (!Directory.Exists(Folder))
        {
            throw new PromptAudioException(
                $"the audio folder '{Folder}' does not exist. Create it and put the prompt '{fileName}' in it, " +
                "or change audioFolder in appsettings.json.");
        }

        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new PromptAudioException(
                $"the prompt '{fileName}' is not in the audio folder '{Folder}'.");
        }

        lock (_sync)
        {
            if (_cache.TryGetValue(fileName, out var cached) &&
                cached.LastWrite == file.LastWriteTimeUtc &&
                cached.Length == file.Length)
            {
                return cached.Audio;
            }
        }

        PromptAudio audio;
        try
        {
            audio = WavPromptLoader.LoadFile(path, MaxPromptSeconds);
        }
        catch (PromptAudioException ex)
        {
            throw new PromptAudioException($"the prompt '{fileName}' cannot be used: {ex.Message}");
        }

        var lastWrite = file.LastWriteTimeUtc;
        lock (_sync)
        {
            _cache[fileName] = (lastWrite, file.Length, audio);
        }

        return audio;
    }

    /// <summary>Every .wav file of the folder with its status, for the startup list.</summary>
    public IReadOnlyList<PromptFileStatus> Scan()
    {
        if (!Directory.Exists(Folder))
        {
            return Array.Empty<PromptFileStatus>();
        }

        var files = new List<PromptFileStatus>();
        foreach (var path in Directory.EnumerateFiles(Folder, "*.wav").OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(path);
            try
            {
                var audio = Load(name);
                files.Add(new PromptFileStatus { Name = name, IsValid = true, Duration = audio.Duration });
            }
            catch (PromptAudioException ex)
            {
                files.Add(new PromptFileStatus { Name = name, IsValid = false, Reason = ex.Message });
            }
            catch (Exception ex)
            {
                files.Add(new PromptFileStatus { Name = name, IsValid = false, Reason = ex.Message });
            }
        }

        return files;
    }
}
