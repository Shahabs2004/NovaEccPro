using System.Net;
using System.Net.Sockets;

namespace NovaIvr.Telephony;

/// <summary>One UDP socket for RTP: sends audio to the caller, receives audio and keys.</summary>
internal sealed class RtpSession : IDisposable
{
    private readonly UdpClient _udp;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;

    public RtpSession(IPAddress bindAddress, int port)
    {
        _udp = new UdpClient(new IPEndPoint(bindAddress, port));
        UdpSocketTuning.TryDisableConnectionReset(_udp.Client);
        LocalPort = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
    }

    public int LocalPort { get; }

    /// <summary>The media address and port the caller negotiated in its SDP.</summary>
    public IPEndPoint? RemoteEndPoint { get; private set; }

    public void SetRemote(IPEndPoint? remote) => RemoteEndPoint = remote;

    /// <summary>
    /// Starts the receive loop. A packet is accepted only when its source address equals the
    /// media address the caller negotiated in its SDP. The address is read for every packet,
    /// so a re-INVITE that changes the media address takes effect at once.
    /// <paramref name="onIgnored"/> is called for a packet from any other address.
    /// <paramref name="onReset"/> is called for a socket reset (Windows ICMP port unreachable);
    /// that does not end the loop. Any other socket error is passed to <paramref name="onError"/>
    /// and ends the loop.
    /// </summary>
    public void StartReceiving(
        Action<byte[]> onPacket,
        Action<IPEndPoint, IPAddress?> onIgnored,
        Action onReset,
        Action<SocketException> onError)
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _receiveTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var result = await _udp.ReceiveAsync(token).ConfigureAwait(false);
                    var negotiated = RemoteEndPoint;
                    if (negotiated == null || !result.RemoteEndPoint.Address.Equals(negotiated.Address))
                    {
                        onIgnored(result.RemoteEndPoint, negotiated?.Address);
                        continue;
                    }

                    onPacket(result.Buffer);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // Windows reports an ICMP port unreachable for an earlier send as a reset on
                    // the next receive. It says nothing about this socket; keep reading.
                    onReset();
                }
                catch (SocketException ex)
                {
                    onError(ex);
                    break;
                }
            }
        });
    }

    public void Send(byte[] packet)
    {
        var remote = RemoteEndPoint;
        if (remote == null)
        {
            return;
        }

        try
        {
            _udp.Send(packet, packet.Length, remote);
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _udp.Dispose();
        try
        {
            _receiveTask?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (Exception)
        {
        }

        _cts?.Dispose();
    }
}
