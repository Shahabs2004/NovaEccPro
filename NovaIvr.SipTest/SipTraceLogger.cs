namespace NovaIvr.SipTest;

/// <summary>Writes to the console and to one local trace file, so nothing is lost after the console scrolls.</summary>
public sealed class SipTraceLogger : IDisposable
{
    private readonly StreamWriter? _writer;
    private readonly object _sync = new();

    public SipTraceLogger(string? logDirectory)
    {
        if (string.IsNullOrWhiteSpace(logDirectory))
        {
            return;
        }

        Directory.CreateDirectory(logDirectory);
        FilePath = Path.Combine(logDirectory, $"sip-test-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        _writer = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            AutoFlush = true,
        };
    }

    public string? FilePath { get; }

    public void Trace(string message)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}";
        Console.WriteLine(line);
        lock (_sync)
        {
            _writer?.WriteLine(line);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _writer?.Dispose();
        }
    }
}
