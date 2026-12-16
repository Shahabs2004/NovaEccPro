using System.Net;
using System.Net.Sockets;

namespace NovaIvr.Telephony;

/// <summary>
/// One UDP socket for RTCP on RTP port + 1 (RFC 3550: the next higher port carries RTCP when the
/// SDP has no a=rtcp line). It reads and discards the packets and never replies. The count is kept
/// so the call summary can show that the control packets arrived and did not disturb the media.
/// </summary>
internal sealed class RtcpSession : IDisposable
{
    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _receiveTask;
    private long _packets;

    public RtcpSession(IPAddress bindAddress, int port, Action<SocketException> onError)
    {
        _udp = new UdpClient(new IPEndPoint(bindAddress, port));
        UdpSocketTuning.TryDisableConnectionReset(_udp.Client);
        LocalPort = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
        _receiveTask = Task.Run(() => ReceiveAsync(onError));
    }

    public int LocalPort { get; }

    /// <summary>The number of RTCP packets read and discarded.</summary>
    public long Packets => Interlocked.Read(ref _packets);

    private async Task ReceiveAsync(Action<SocketException> onError)
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await _udp.ReceiveAsync(_cts.Token).ConfigureAwait(false);
                Interlocked.Increment(ref _packets);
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
                // An ICMP port unreachable for an earlier send. Nothing to do; keep reading.
                continue;
            }
            catch (SocketException ex)
            {
                onError(ex);
                break;
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _udp.Dispose();
        try
        {
            _receiveTask.Wait(TimeSpan.FromSeconds(1));
        }
        catch (Exception)
        {
        }

        _cts.Dispose();
    }
}
