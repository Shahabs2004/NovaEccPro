using System.Diagnostics;

using System.Runtime.Versioning;

namespace NovaIvr.Engine;

[SupportedOSPlatform("windows")]

/// <summary>
/// Thin wrapper over the Windows Event Log. The source "NovaIvrEngine" is created by the install
/// script; the engine only writes when the source already exists and never creates it. Every call
/// is guarded so a missing source or a write failure never stops the engine.
/// </summary>
public static class EngineEventLog
{
    public const string Source = "NovaIvrEngine";
    public const string LogName = "Application";

    private static bool? _sourceExists;

    private static bool SourceExistsSafe()
    {
        if (_sourceExists.HasValue)
        {
            return _sourceExists.Value;
        }

        try
        {
            _sourceExists = EventLog.SourceExists(Source);
        }
        catch
        {
            _sourceExists = false;
        }

        return _sourceExists.Value;
    }

    public static void WriteInformation(string message)
    {
        Write(EventLogEntryType.Information, message);
    }

    public static void WriteWarning(string message)
    {
        Write(EventLogEntryType.Warning, message);
    }

    public static void WriteError(string message)
    {
        Write(EventLogEntryType.Error, message);
    }

    private static void Write(EventLogEntryType type, string message)
    {
        if (!SourceExistsSafe())
        {
            return;
        }

        try
        {
            using var log = new EventLog(LogName);
            log.Source = Source;
            log.WriteEntry(message, type);
        }
        catch
        {
            // Never let event log problems affect the engine.
        }
    }
}