using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Logging;

namespace Nova.Portal;

/// <summary>Maps a bind failure to one clear message when the port is in use or blocked.</summary>
public static class PortalPortInUse
{
    private const int ErrorAddressAlreadyInUse = 10048;
    private const int ErrorAccessDenied = 10013;

    public static string? GetMessage(Exception? exception)
    {
        if (exception is null) return null;

        foreach (var current in Enumerate(exception))
        {
            if (current is AddressInUseException)
                return Message();

            if (current is SocketException socket)
            {
                if (socket.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
                    return Message();
                if (socket.ErrorCode is ErrorAddressAlreadyInUse or ErrorAccessDenied)
                    return Message();
            }

            var name = current.GetType().FullName ?? current.GetType().Name;
            if (name.IndexOf("AddressInUse", StringComparison.OrdinalIgnoreCase) >= 0)
                return Message();

            var text = current.Message ?? "";
            if (text.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Only one usage of each socket address", StringComparison.OrdinalIgnoreCase)
                || text.Contains("permission denied", StringComparison.OrdinalIgnoreCase)
                && text.Contains("bind", StringComparison.OrdinalIgnoreCase))
                return Message();
        }

        return null;
    }

    private static IEnumerable<Exception> Enumerate(Exception exception)
    {
        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
                foreach (var nested in Enumerate(inner))
                    yield return nested;
        }

        for (var current = exception; current is not null; current = current.InnerException)
            yield return current;
    }

    /// <summary>
    /// Reports a startup failure that is caused by the port. Returns the exit code (1) when the
    /// exception is a port-in-use error, otherwise null so the caller can rethrow.
    /// </summary>
    public static int? ReportStartupFailure(Exception exception, ILogger logger, TextWriter output)
    {
        var message = GetMessage(exception);
        if (message is null) return null;

        try
        {
            logger.LogCritical("{Message}", message);
        }
        catch
        {
            // A logging provider may already be disposed when startup fails.
        }

        try
        {
            output.WriteLine(message);
        }
        catch
        {
            // Reporting must never throw.
        }

        return 1;
    }

    private static string Message() =>
        "The portal could not start because the port is already in use or blocked (Windows socket error 10013 or 10048).";
}
