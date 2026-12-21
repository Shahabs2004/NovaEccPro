using System.ComponentModel;
using System.Globalization;
using System.Net.Sockets;
using Microsoft.Data.SqlClient;
using NovaIvr.Data;
using NovaIvr.Telephony;

namespace NovaIvr.Engine;

/// <summary>
/// Test seams for the engine start path. The production values use the real store, the system
/// clock, real delays and the Windows Event Log.
/// </summary>
internal sealed class EngineStartHooks
{
    public Func<string, IWorkflowStore>? StoreFactory { get; init; }
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }
    public string? LogDirectory { get; init; }
    public Action<string>? LogLine { get; init; }
    public Action<string>? EventWarning { get; init; }
    public Action<string>? EventInformation { get; init; }
    public Action<string>? EventError { get; init; }
    public Func<TimeSpan, bool>? RequestAdditionalTime { get; init; }
}

/// <summary>Thrown when the start failed after the database wait started and the error was already reported to the Event Log.</summary>
internal sealed class EngineDatabaseStartWaitException : InvalidOperationException
{
    public EngineDatabaseStartWaitException(string message) : base(message)
    {
    }
}

/// <summary>
/// Transient database error classification, backoff and message formatting for the service start wait.
/// Only the allow-list below is retried; every other error fails at once.
/// </summary>
internal static class EngineDatabaseStartWait
{
    public const int DefaultWaitSeconds = 300;
    public const double InitialDelaySeconds = 2;
    public const double MaxDelaySeconds = 15;
    public static readonly TimeSpan Slice = TimeSpan.FromSeconds(30);

    /// <summary>
    /// SQL error numbers that can clear up by themselves at boot: server not found or not reachable,
    /// network error, timeout, server busy, database starting up or temporarily unavailable.
    /// Login failures (18456), permission errors (229), missing schema/objects (208) and 4060 stay permanent.
    /// </summary>
    public static readonly IReadOnlySet<int> TransientSqlErrors = new HashSet<int>
    {
        -2, -1, 2, 20, 53, 64, 121, 233, 258,
        924, 927, 942, 951, 1205,
        40197, 40501, 40540, 40613, 10928, 10929, 49918, 49919, 49920,
        10053, 10054, 10060, 10061, 11001, 1225,
    };

    public static bool IsTransient(Exception? exception)
    {
        if (exception is null)
        {
            return false;
        }

        switch (exception)
        {
            case AggregateException aggregate:
                return aggregate.InnerExceptions.Any(IsTransient);

            case IvrStoreException store:
                if (store.SqlErrorNumber is int number && TransientSqlErrors.Contains(number))
                {
                    return true;
                }

                return IsTransient(store.InnerException);

            case SqlException sql:
                foreach (SqlError sqlError in sql.Errors)
                {
                    if (TransientSqlErrors.Contains(sqlError.Number))
                    {
                        return true;
                    }
                }

                return IsTransient(sql.InnerException);

            case TimeoutException:
            case SocketException:
            case Win32Exception:
                return true;

            default:
                return IsTransient(exception.InnerException);
        }
    }

    public static (int? Number, string Text) ExtractSqlError(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is IvrStoreException store && store.SqlErrorNumber.HasValue)
            {
                return (store.SqlErrorNumber, store.SqlErrorText ?? current.Message);
            }

            if (current is SqlException sql)
            {
                return (sql.Number, sql.Message);
            }

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    var found = ExtractSqlError(inner);
                    if (found.Number.HasValue)
                    {
                        return found;
                    }
                }
            }
        }

        return (null, exception.Message);
    }

    public static string Redact(string? text, string? connectionString, string? password)
    {
        var result = text ?? "";
        if (!string.IsNullOrEmpty(password))
        {
            result = result.Replace(password, "***", StringComparison.Ordinal);
        }

        if (!string.IsNullOrEmpty(connectionString))
        {
            result = result.Replace(connectionString, "***", StringComparison.Ordinal);
        }

        return result;
    }

    public static string FormatDetail(
        Exception exception,
        string server,
        string database,
        string? connectionString,
        string? password)
    {
        var (number, text) = ExtractSqlError(exception);
        var redacted = Redact(text, connectionString, password);
        var detail = number.HasValue
            ? $"SQL error {number.Value}: {redacted}"
            : $"{exception.GetType().Name}: {redacted}";
        return $"server '{server}', database '{database}', {detail}";
    }

    /// <summary>Backoff after the failed attempt number: 2 s, 4 s, 8 s, then 15 s.</summary>
    public static TimeSpan NextDelay(int attempt)
    {
        var seconds = InitialDelaySeconds * Math.Pow(2, Math.Max(0, attempt - 1));
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxDelaySeconds));
    }

    public static string FormatSeconds(TimeSpan span) =>
        span.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture);
}

/// <summary>
/// Keeps the SCM start-pending time covered for the whole service start: one 30 s slice is
/// requested before the first check, then a new 30 s slice every 20 s until the start returns.
/// Console mode never requests additional time.
/// </summary>
internal sealed class EngineStartTimeRenewal : IDisposable
{
    public static readonly TimeSpan RenewalInterval = TimeSpan.FromSeconds(20);
    private readonly ITimer? _timer;

    private EngineStartTimeRenewal(ITimer? timer) => _timer = timer;

    public static EngineStartTimeRenewal Start(bool isService, EngineStartHooks hooks)
    {
        if (!isService || hooks.RequestAdditionalTime == null)
        {
            return new EngineStartTimeRenewal(null);
        }

        hooks.RequestAdditionalTime(EngineDatabaseStartWait.Slice);
        ITimer? timer = null;
        try
        {
            timer = hooks.TimeProvider.CreateTimer(
                _ => hooks.RequestAdditionalTime(EngineDatabaseStartWait.Slice),
                null,
                RenewalInterval,
                RenewalInterval);
        }
        catch (Exception)
        {
            timer = null;
        }

        return new EngineStartTimeRenewal(timer);
    }

    public void Dispose()
    {
        try
        {
            _timer?.Dispose();
        }
        catch (Exception)
        {
        }
    }
}

/// <summary>
/// Engine log lines written before the SIP server exists (during the database start wait).
/// The file has the normal engine name and folder: logs\nova-ivr-engine-YYYYMMDD.log.
/// </summary>
internal sealed class EngineStartupLog : IDisposable
{
    private readonly SipLog? _file;
    private readonly Action<string>? _capture;

    public EngineStartupLog(string? logDirectory, string logLevel, Action<string>? capture)
    {
        _capture = capture;
        if (string.IsNullOrWhiteSpace(logDirectory))
        {
            return;
        }

        try
        {
            _file = new SipLog(logDirectory, logLevel, new SipLogOptions
            {
                FilePrefix = "nova-ivr-engine-",
                StopMessage = "Stopping the engine.",
                LogDemoPrompt = false,
            });
        }
        catch (Exception)
        {
            // A log folder or log level problem must never stop the start wait.
            _file = null;
        }
    }

    public void Warn(string message)
    {
        _capture?.Invoke(message);
        _file?.Warn(message);
    }

    public void Info(string message)
    {
        _capture?.Invoke(message);
        _file?.Info(message);
    }

    public void Error(string message)
    {
        _capture?.Invoke(message);
        _file?.Error(message);
    }

    public void Dispose() => _file?.Dispose();
}
