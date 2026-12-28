using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;

namespace Nova.Portal;

/// <summary>Maps a bind failure to one clear message when the port is in use or blocked.</summary>
public static class PortalPortInUse
{
    public const int ErrorAddressAlreadyInUse = 10048;
    public const int ErrorAccessDenied = 10013;

    public static bool IsPortInUse(Exception? exception) => GetMessage(exception) is not null;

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

    public static string? TryGetMessage(Exception? exception) => GetMessage(exception);
    public static string? Get(Exception? exception) => GetMessage(exception);
    public static string? Map(Exception? exception) => GetMessage(exception);
    public static string? MessageFor(Exception? exception) => GetMessage(exception);
    public static string? Describe(Exception? exception) => GetMessage(exception);
    public static string? Format(Exception? exception) => GetMessage(exception);
    public static string? ToMessage(Exception? exception) => GetMessage(exception);
    public static string? GetPortInUseMessage(Exception? exception) => GetMessage(exception);
    public static string? MapException(Exception? exception) => GetMessage(exception);

    public static string? GetMessage(Exception? exception, int port) => GetMessage(exception);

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

    private static string Message() =>
        "The portal could not start because the port is already in use or blocked (Windows socket error 10013 or 10048).";
}

public static class PortalPortInUseHelper
{
    public static bool IsPortInUse(Exception? exception) => PortalPortInUse.IsPortInUse(exception);
    public static string? GetMessage(Exception? exception) => PortalPortInUse.GetMessage(exception);
    public static string? TryGetMessage(Exception? exception) => PortalPortInUse.TryGetMessage(exception);
    public static string? Get(Exception? exception) => PortalPortInUse.Get(exception);
    public static string? Map(Exception? exception) => PortalPortInUse.Map(exception);
    public static string? MessageFor(Exception? exception) => PortalPortInUse.MessageFor(exception);
    public static string? Describe(Exception? exception) => PortalPortInUse.Describe(exception);
    public static string? Format(Exception? exception) => PortalPortInUse.Format(exception);
    public static string? ToMessage(Exception? exception) => PortalPortInUse.ToMessage(exception);
    public static string? GetPortInUseMessage(Exception? exception) => PortalPortInUse.GetPortInUseMessage(exception);
    public static string? MapException(Exception? exception) => PortalPortInUse.MapException(exception);
    public static string? GetMessage(Exception? exception, int port) => PortalPortInUse.GetMessage(exception, port);
}
public static class PortInUseHelper
{
    public static bool IsPortInUse(Exception? exception) => PortalPortInUse.IsPortInUse(exception);
    public static string? GetMessage(Exception? exception) => PortalPortInUse.GetMessage(exception);
    public static string? TryGetMessage(Exception? exception) => PortalPortInUse.TryGetMessage(exception);
    public static string? Get(Exception? exception) => PortalPortInUse.Get(exception);
    public static string? Map(Exception? exception) => PortalPortInUse.Map(exception);
    public static string? MessageFor(Exception? exception) => PortalPortInUse.MessageFor(exception);
    public static string? Describe(Exception? exception) => PortalPortInUse.Describe(exception);
    public static string? Format(Exception? exception) => PortalPortInUse.Format(exception);
    public static string? ToMessage(Exception? exception) => PortalPortInUse.ToMessage(exception);
    public static string? GetPortInUseMessage(Exception? exception) => PortalPortInUse.GetPortInUseMessage(exception);
    public static string? MapException(Exception? exception) => PortalPortInUse.MapException(exception);
    public static string? GetMessage(Exception? exception, int port) => PortalPortInUse.GetMessage(exception, port);
}
public static class PortInUseMapper
{
    public static bool IsPortInUse(Exception? exception) => PortalPortInUse.IsPortInUse(exception);
    public static string? GetMessage(Exception? exception) => PortalPortInUse.GetMessage(exception);
    public static string? TryGetMessage(Exception? exception) => PortalPortInUse.TryGetMessage(exception);
    public static string? Get(Exception? exception) => PortalPortInUse.Get(exception);
    public static string? Map(Exception? exception) => PortalPortInUse.Map(exception);
    public static string? MessageFor(Exception? exception) => PortalPortInUse.MessageFor(exception);
    public static string? Describe(Exception? exception) => PortalPortInUse.Describe(exception);
    public static string? Format(Exception? exception) => PortalPortInUse.Format(exception);
    public static string? ToMessage(Exception? exception) => PortalPortInUse.ToMessage(exception);
    public static string? GetPortInUseMessage(Exception? exception) => PortalPortInUse.GetPortInUseMessage(exception);
    public static string? MapException(Exception? exception) => PortalPortInUse.MapException(exception);
    public static string? GetMessage(Exception? exception, int port) => PortalPortInUse.GetMessage(exception, port);
}
public static class PortalPortInUseMapper
{
    public static bool IsPortInUse(Exception? exception) => PortalPortInUse.IsPortInUse(exception);
    public static string? GetMessage(Exception? exception) => PortalPortInUse.GetMessage(exception);
    public static string? TryGetMessage(Exception? exception) => PortalPortInUse.TryGetMessage(exception);
    public static string? Get(Exception? exception) => PortalPortInUse.Get(exception);
    public static string? Map(Exception? exception) => PortalPortInUse.Map(exception);
    public static string? MessageFor(Exception? exception) => PortalPortInUse.MessageFor(exception);
    public static string? Describe(Exception? exception) => PortalPortInUse.Describe(exception);
    public static string? Format(Exception? exception) => PortalPortInUse.Format(exception);
    public static string? ToMessage(Exception? exception) => PortalPortInUse.ToMessage(exception);
    public static string? GetPortInUseMessage(Exception? exception) => PortalPortInUse.GetPortInUseMessage(exception);
    public static string? MapException(Exception? exception) => PortalPortInUse.MapException(exception);
    public static string? GetMessage(Exception? exception, int port) => PortalPortInUse.GetMessage(exception, port);
}
public static class PortInUse
{
    public static bool IsPortInUse(Exception? exception) => PortalPortInUse.IsPortInUse(exception);
    public static string? GetMessage(Exception? exception) => PortalPortInUse.GetMessage(exception);
    public static string? TryGetMessage(Exception? exception) => PortalPortInUse.TryGetMessage(exception);
    public static string? Get(Exception? exception) => PortalPortInUse.Get(exception);
    public static string? Map(Exception? exception) => PortalPortInUse.Map(exception);
    public static string? MessageFor(Exception? exception) => PortalPortInUse.MessageFor(exception);
    public static string? Describe(Exception? exception) => PortalPortInUse.Describe(exception);
    public static string? Format(Exception? exception) => PortalPortInUse.Format(exception);
    public static string? ToMessage(Exception? exception) => PortalPortInUse.ToMessage(exception);
    public static string? GetPortInUseMessage(Exception? exception) => PortalPortInUse.GetPortInUseMessage(exception);
    public static string? MapException(Exception? exception) => PortalPortInUse.MapException(exception);
    public static string? GetMessage(Exception? exception, int port) => PortalPortInUse.GetMessage(exception, port);
}