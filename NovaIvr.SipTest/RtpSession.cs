using System.Net;
using System.Net.Sockets;

namespace NovaIvr.SipTest;

/// <summary>One UDP socket for RTP: sends audio to the caller, receives audio and keys.</summary>
public sealed class RtpSession : IDisposable
{
    private readonly UdpClient _udp;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;

    public RtpSession(IPAddress bindAddress, int port)
    {
        _udp = new UdpClient(new IPEndPoint(bindAddress, port));
        LocalPort = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
    }

    public int LocalPort { get; }

    public IPEndPoint? RemoteEndPoint { get; private set; }

    public void SetRemote(IPEndPoint? remote) => RemoteEndPoint = remote;

    public void StartReceiving(Action<byte[]> onPacket, IPAddress peerAddress)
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
                    if (!result.RemoteEndPoint.Address.Equals(peerAddress))
                    {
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
                catch (SocketException)
                {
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
        _cts?.Cancel();
        _udp.Dispose();
        _cts?.Dispose();
    }
}
