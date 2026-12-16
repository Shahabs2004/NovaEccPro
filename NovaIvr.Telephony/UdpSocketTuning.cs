using System.Net.Sockets;

namespace NovaIvr.Telephony;

/// <summary>
/// Windows reports an ICMP port unreachable on a UDP socket as a connection reset on the next
/// receive. On a media socket that is normal: the phone may stop listening for a moment. This
/// helper turns that reporting off, so a receive does not fail at all.
/// </summary>
internal static class UdpSocketTuning
{
    /// <summary>SIO_UDP_CONNRESET: 0x9800000C, from the Windows socket options.</summary>
    private const int SioUdpConnReset = unchecked((int)0x9800000C);

    /// <summary>True when this platform has the ioctl. Linux and macOS do not.</summary>
    public static bool Supported => OperatingSystem.IsWindows();

    /// <summary>
    /// Tries to turn off the connection-reset reporting on the socket. Returns false when the
    /// platform does not support it; the receive loop then ignores and counts the reset instead.
    /// </summary>
    public static bool TryDisableConnectionReset(Socket socket)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            socket.IOControl(SioUdpConnReset, new byte[] { 0, 0, 0, 0 }, null);
            return true;
        }
        catch (Exception)
        {
            // A socket that is already closed, or a platform that rejects the option.
            return false;
        }
    }
}
