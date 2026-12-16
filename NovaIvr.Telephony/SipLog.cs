namespace NovaIvr.Telephony;

public enum SipLogLevel
{
    Trace = 0,
    Debug = 1,
    Information = 2,
    Warning = 3,
    Error = 4,
    None = 5,
}

/// <summary>
/// Writes to the console and to one log file per day in a logs folder.
/// Files older than 14 days are deleted, so the folder stays small.
/// </summary>
public sealed class SipLog : IDisposable
{
    public const int KeepDays = 14;
    private const string FilePrefix = "nova-ivr-siptest-";

    private readonly string? _directory;
    private readonly SipLogLevel _minimum;
    private readonly object _sync = new();
    private StreamWriter? _writer;
    private DateTime _fileDate;

    public SipLog(string? logDirectory, string level)
    {
        _minimum = ParseLevel(level);
        if (string.IsNullOrWhiteSpace(logDirectory))
        {
            return;
        }

        _directory = logDirectory;
        Directory.CreateDirectory(logDirectory);
        DeleteOldFiles();
        OpenFor(DateTime.Today);
    }

    /// <summary>The current log file, or null when logging goes to the console only.</summary>
    public string? FilePath { get; private set; }

    public static SipLogLevel ParseLevel(string level)
    {
        if (Enum.TryParse<SipLogLevel>(level, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        throw new SipTestConfigurationException($"logLevel '{level}' is not valid. Use Trace, Debug, Information, Warning, Error or None.");
    }

    public void Trace(string message) => Write(SipLogLevel.Trace, message);

    public void Debug(string message) => Write(SipLogLevel.Debug, message);

    public void Info(string message) => Write(SipLogLevel.Information, message);

    public void Warn(string message) => Write(SipLogLevel.Warning, message);

    public void Error(string message) => Write(SipLogLevel.Error, message);

    public void Write(SipLogLevel level, string message)
    {
        if (level < _minimum || level == SipLogLevel.None)
        {
            return;
        }

        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {level.ToString().ToUpperInvariant(),-11} {message}";
        Console.WriteLine(line);

        if (_directory == null)
        {
            return;
        }

        lock (_sync)
        {
            var today = DateTime.Today;
            if (today != _fileDate)
            {
                OpenFor(today);
                DeleteOldFiles();
            }

            _writer?.WriteLine(line);
        }
    }

    private void OpenFor(DateTime date)
    {
        _writer?.Dispose();
        _fileDate = date;
        FilePath = Path.Combine(_directory!, $"{FilePrefix}{date:yyyyMMdd}.log");
        _writer = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            AutoFlush = true,
        };
    }

    private void DeleteOldFiles()
    {
        if (_directory == null)
        {
            return;
        }

        var oldest = DateTime.Today.AddDays(-KeepDays);
        try
        {
            foreach (var file in Directory.EnumerateFiles(_directory, $"{FilePrefix}*.log"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var dateText = name[FilePrefix.Length..];
                if (DateTime.TryParseExact(dateText, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var date) &&
                    date < oldest)
                {
                    File.Delete(file);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}
