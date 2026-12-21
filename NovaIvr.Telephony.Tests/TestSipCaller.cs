using System.Net;
using System.Net.Sockets;
using NovaIvr.Telephony;
using SIPSorcery.SIP;

namespace NovaIvr.Telephony.Tests;

/// <summary>A SIPSorcery caller for the tests. Sends SIP over UDP on the loopback and sends/receives RTP.</summary>
internal sealed class TestSipCaller : IDisposable
{
    private readonly SIPTransport _transport;
    private readonly UdpClient _rtp;
    private readonly IPAddress _address;
    private readonly IPAddress _rtpAddress;
    private readonly int _rtpPort;
    private readonly SIPURI _serverUri;
    private readonly SIPURI _localUri;
    private readonly string _fromTag = $"caller{Guid.NewGuid():N}"[..12];
    private TaskCompletionSource<SIPResponse> _inviteResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<SIPResponse> _optionsResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _byeReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private readonly List<string> _keys = new();
    private readonly List<RtpPacketInfo> _packets = new();
    private readonly Dictionary<int, int> _payloadTypeCounts = new();
    private readonly Dictionary<byte, int> _payloadByteCounts = new();
    private readonly object _sync = new();
    private readonly string _number;

    private IPEndPoint? _serverMedia;
    private string? _serverTag;
    private int _cseq;
    private int _lastInviteCSeq;
    private ushort _sequence = 1000;
    private uint _timestamp;
    private int _rtpPacketsReceived;
    private int _byeCount;

    public TestSipCaller(
        IPEndPoint serverEndPoint,
        string number = "888",
        string localAddress = "127.0.0.1",
        string? rtpAddress = null)
    {
        _number = number;
        _address = IPAddress.Parse(localAddress);
        _rtpAddress = IPAddress.Parse(rtpAddress ?? localAddress);
        _transport = new SIPTransport();
        var sipPort = 0;
        for (var attempt = 1; ; attempt++)
        {
            sipPort = FreeUdpPort(_address);
            try
            {
                _transport.AddSIPChannel(new SIPUDPChannel(new IPEndPoint(_address, sipPort)));
                break;
            }
            catch (Exception) when (attempt < 10)
            {
                // Another test can take the port between the probe and the bind, and Windows can
                // refuse a port from its excluded range. Try another port.
            }
        }

        for (var attempt = 1; ; attempt++)
        {
            _rtpPort = FreeUdpPort(_rtpAddress);
            try
            {
                _rtp = new UdpClient(new IPEndPoint(_rtpAddress, _rtpPort));
                break;
            }
            catch (Exception) when (attempt < 10)
            {
            }
        }
        _transport.SIPTransportRequestReceived += OnRequestAsync;
        _transport.SIPTransportResponseReceived += OnResponseAsync;
        _serverUri = SIPURI.ParseSIPURI($"sip:{number}@{serverEndPoint.Address}:{serverEndPoint.Port}");
        _localUri = SIPURI.ParseSIPURI($"sip:{_number}@{_address}:{sipPort}");
        _ = Task.Run(ReceiveRtpAsync);
    }

    public string CallId { get; } = Guid.NewGuid().ToString("N");

    public int RtpPacketsReceived => Volatile.Read(ref _rtpPacketsReceived);

    /// <summary>Every RTP packet the caller received, in order, with its header fields.</summary>
    public IReadOnlyList<RtpPacketInfo> ReceivedPackets
    {
        get { lock (_sync) { return _packets.ToArray(); } }
    }

    /// <summary>One received RTP packet.</summary>
    public readonly record struct RtpPacketInfo(
        byte PayloadType,
        ushort Sequence,
        uint Timestamp,
        bool Marker,
        int PayloadLength,
        byte FirstPayloadByte);

    /// <summary>The address this caller puts in its SDP and sends its RTP from.</summary>
    public IPAddress RtpAddress => _rtpAddress;

    /// <summary>The socket this caller sends its RTP from.</summary>
    public UdpClient RtpSocket => _rtp;

    public int RtpPort => _rtpPort;

    public int PacketsWithPayloadType(int payloadType)
    {
        lock (_sync)
        {
            return _payloadTypeCounts.TryGetValue(payloadType, out var count) ? count : 0;
        }
    }

    /// <summary>How many audio packets carried this payload byte in the first sample position.</summary>
    public int PacketsWithFirstPayloadByte(byte value)
    {
        lock (_sync)
        {
            return _payloadByteCounts.TryGetValue(value, out var count) ? count : 0;
        }
    }

    /// <summary>The number of different payload bytes seen in the first sample position.</summary>
    public int DistinctFirstPayloadBytes
    {
        get
        {
            lock (_sync)
            {
                return _payloadByteCounts.Count;
            }
        }
    }

    public bool ByeReceived => _byeReceived.Task.IsCompleted;

    /// <summary>How many BYE requests the program sent to this caller.</summary>
    public int ByeCount => Volatile.Read(ref _byeCount);

    /// <summary>The RTP address and port that the program put in its SDP answer.</summary>
    public IPEndPoint? ServerMediaEndPoint => _serverMedia;

    /// <summary>Binds a second RTP socket on another loopback address, for a media-address change.</summary>
    public static (UdpClient Socket, int Port) OpenRtpOn(string address)
    {
        var socket = new UdpClient(new IPEndPoint(IPAddress.Parse(address), 0));
        return (socket, ((IPEndPoint)socket.Client.LocalEndPoint!).Port);
    }

    public static int FreeUdpPort(IPAddress address)
    {
        using var probe = new UdpClient(new IPEndPoint(address, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    /// <summary>
    /// The first even port of a block of free UDP ports. The block is taken from a fixed region,
    /// not the ephemeral range: on Windows, ports inside an excluded range (Hyper-V reservations)
    /// can be given out for port 0 but cannot be bound by name.
    /// </summary>
    public static int FreeRtpRange(IPAddress address, int portCount)
    {
        var offset = Random.Shared.Next(0, 4000) * 2;
        for (var round = 0; round < 2; round++)
        {
            for (var start = 21000 + offset; start + portCount <= 44000; start += 2)
            {
                if (IsRangeFree(address, start, portCount))
                {
                    return start;
                }
            }

            offset = 0;
        }

        throw new InvalidOperationException($"No free UDP port block of {portCount} ports for the test.");
    }

    private static bool IsRangeFree(IPAddress address, int start, int count)
    {
        var sockets = new List<UdpClient>();
        try
        {
            for (var port = start; port < start + count; port++)
            {
                sockets.Add(new UdpClient(new IPEndPoint(address, port)));
            }

            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        finally
        {
            foreach (var socket in sockets)
            {
                socket.Dispose();
            }
        }
    }

    /// <summary>True when any program holds this UDP port on the address. It binds a probe on the port and closes it.</summary>
    public static bool IsUdpPortBound(IPAddress address, int port)
    {
        try
        {
            using var probe = new UdpClient(new IPEndPoint(address, port));
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }

    /// <summary>Sends RTCP packets (payload type 200) to the given port, as a phone or CUCM would.</summary>
    public async Task SendRtcpToAsync(int port, int count = 1)
    {
        var packet = new byte[28];
        packet[0] = 0x81; // version 2, report count 1
        packet[1] = 200;  // RTCP sender report
        packet[2] = 0;
        packet[3] = 6;    // length in 32-bit words minus one
        for (var i = 0; i < count; i++)
        {
            await _rtp.SendAsync(packet, packet.Length, new IPEndPoint(_serverMedia!.Address, port));
            await Task.Delay(20);
        }
    }

    /// <summary>Closes the caller's RTP socket, so the program sends to a port where nothing listens.</summary>
    public void CloseRtpSocket()
    {
        try
        {
            _rtp.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public async Task<SIPResponse> InviteAsync(
        bool withOffer = true,
        string direction = "a=sendrecv",
        string[]? codecs = null,
        int telephoneEventPayloadType = 101,
        int timeoutMs = 8000)
    {
        var invite = BuildInvite(withOffer, direction, codecs, telephoneEventPayloadType);
        await _transport.SendRequestAsync(invite);
        var response = await WaitAsync(_inviteResponse.Task, timeoutMs);

        if (response.Status == SIPResponseStatusCodesEnum.Ok)
        {
            _serverTag = response.Header.To?.ToTag;
            ApplyServerSdp(response.Body);
            await SendAckAsync(!withOffer);
        }

        return response;
    }

    /// <summary>Sends a re-INVITE in the same dialog, for hold or resume.</summary>
    public async Task<SIPResponse> ReInviteAsync(string direction, int timeoutMs = 8000)
    {
        _inviteResponse = new TaskCompletionSource<SIPResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reInvite = BuildInvite(true, direction, null, 101);
        await _transport.SendRequestAsync(reInvite);

        var response = await WaitAsync(_inviteResponse.Task, timeoutMs);
        if (response.Status == SIPResponseStatusCodesEnum.Ok)
        {
            _serverTag = response.Header.To?.ToTag;
            ApplyServerSdp(response.Body);
            await SendAckAsync(false);
        }

        return response;
    }

    /// <summary>Sends the INVITE and a CANCEL at once, to test a call that is cancelled.</summary>
    public async Task InviteAndCancelAsync()
    {
        var invite = BuildInvite(true, "a=sendrecv", null, 101);
        await _transport.SendRequestAsync(invite);

        var cancel = SIPRequest.GetRequest(SIPMethodsEnum.CANCEL, _serverUri);
        cancel.Header.From = new SIPFromHeader(null, _localUri, _fromTag);
        cancel.Header.To = new SIPToHeader(null, _serverUri, null);
        cancel.Header.CallId = CallId;
        cancel.Header.CSeq = _lastInviteCSeq;
        cancel.Header.MaxForwards = 70;
        await _transport.SendRequestAsync(cancel);
    }

    public async Task<SIPResponse> OptionsAsync(int timeoutMs = 8000)
    {
        var options = SIPRequest.GetRequest(SIPMethodsEnum.OPTIONS, _serverUri);
        options.Header.From = new SIPFromHeader(null, _localUri, _fromTag);
        options.Header.To = new SIPToHeader(null, _serverUri, null);
        options.Header.CallId = CallId;
        options.Header.CSeq = ++_cseq;
        options.Header.Contact = new List<SIPContactHeader> { new(null, _localUri) };
        options.Header.MaxForwards = 70;
        await _transport.SendRequestAsync(options);
        return await WaitAsync(_optionsResponse.Task, timeoutMs);
    }

    public async Task HangUpAsync()
    {
        var bye = SIPRequest.GetRequest(SIPMethodsEnum.BYE, _serverUri);
        bye.Header.From = new SIPFromHeader(null, _localUri, _fromTag);
        bye.Header.To = new SIPToHeader(null, _serverUri, _serverTag);
        bye.Header.CallId = CallId;
        bye.Header.CSeq = ++_cseq;
        bye.Header.MaxForwards = 70;
        await _transport.SendRequestAsync(bye);
    }

    /// <summary>
    /// Sends one RFC 4733 key press: several packets of the same event with one RTP timestamp,
    /// the last one with the end bit. The end bit is repeated <paramref name="endRepeats"/> times,
    /// as some phones do.
    /// </summary>
    public async Task SendKeyAsync(char digit, int endRepeats = 1)
    {
        var keyEvent = digit switch
        {
            >= '0' and <= '9' => digit - '0',
            '*' => 10,
            '#' => 11,
            _ => throw new ArgumentOutOfRangeException(nameof(digit)),
        };

        for (var i = 0; i < 3; i++)
        {
            var packet = BuildEventPacket(keyEvent, 160 * (i + 1), end: false);
            _rtp.Send(packet, packet.Length, _serverMedia!);
            await Task.Delay(30);
        }

        for (var i = 0; i < endRepeats; i++)
        {
            var packet = BuildEventPacket(keyEvent, 160 * 4, end: true);
            _rtp.Send(packet, packet.Length, _serverMedia!);
            await Task.Delay(30);
        }

        // RFC 4733: all packets of one event carry the same timestamp. The next event starts after it.
        _timestamp += 160 * 4;
    }

    private SIPRequest BuildInvite(
        bool withOffer,
        string direction,
        string[]? codecs,
        int telephoneEventPayloadType,
        string? sdpAddress = null,
        int? sdpPort = null)
    {
        var invite = SIPRequest.GetRequest(SIPMethodsEnum.INVITE, _serverUri);
        invite.Header.From = new SIPFromHeader(null, _localUri, _fromTag);
        invite.Header.To = new SIPToHeader(null, _serverUri, null);
        invite.Header.CallId = CallId;
        invite.Header.CSeq = _lastInviteCSeq = ++_cseq;
        invite.Header.Contact = new List<SIPContactHeader> { new(null, _localUri) };
        invite.Header.MaxForwards = 70;
        invite.Header.UserAgent = "NovaIvr.SipTest.Tests";

        if (withOffer)
        {
            invite.Header.ContentType = "application/sdp";
            invite.Body = BuildSdp(direction, codecs, telephoneEventPayloadType, sdpAddress, sdpPort);
        }

        return invite;
    }

    private async Task<SIPResponse> WaitAsync(Task<SIPResponse> task, int timeoutMs)
    {
        var completed = await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(false);
        if (completed != task)
        {
            throw new TimeoutException($"No SIP response within {timeoutMs} ms.");
        }

        return await task.ConfigureAwait(false);
    }

    private Task OnResponseAsync(SIPEndPoint local, SIPEndPoint remote, SIPResponse response)
    {
        if (response.Header.CSeqMethod == SIPMethodsEnum.INVITE && response.Status >= SIPResponseStatusCodesEnum.Ok)
        {
            _inviteResponse.TrySetResult(response);
        }
        else if (response.Header.CSeqMethod == SIPMethodsEnum.OPTIONS && response.Status >= SIPResponseStatusCodesEnum.Ok)
        {
            _optionsResponse.TrySetResult(response);
        }

        return Task.CompletedTask;
    }

    private async Task OnRequestAsync(SIPEndPoint local, SIPEndPoint remote, SIPRequest request)
    {
        if (request.Method == SIPMethodsEnum.BYE)
        {
            var ok = SIPResponse.GetResponse(request, SIPResponseStatusCodesEnum.Ok, null);
            await _transport.SendResponseAsync(ok);
            Interlocked.Increment(ref _byeCount);
            _byeReceived.TrySetResult(true);
        }
    }

    private async Task SendAckAsync(bool withAnswer)
    {
        var ack = SIPRequest.GetRequest(SIPMethodsEnum.ACK, _serverUri);
        ack.Header.From = new SIPFromHeader(null, _localUri, _fromTag);
        ack.Header.To = new SIPToHeader(null, _serverUri, _serverTag);
        ack.Header.CallId = CallId;
        ack.Header.CSeq = _lastInviteCSeq;
        ack.Header.MaxForwards = 70;

        if (withAnswer)
        {
            ack.Header.ContentType = "application/sdp";
            ack.Body = BuildSdp("a=sendrecv", null, 101);
        }

        await _transport.SendRequestAsync(ack);
    }

    /// <summary>Sends one ordinary G.711 audio packet from this caller's RTP address.</summary>
    public async Task SendAudioAsync()
    {
        await SendAudioFromAsync(_rtp);
    }

    /// <summary>Sends <paramref name="count"/> ordinary G.711 audio packets from the given socket.</summary>
    public async Task SendAudioFromAsync(UdpClient socket, int count = 1)
    {
        var payload = new byte[160];
        Array.Fill(payload, (byte)0xFF);
        for (var i = 0; i < count; i++)
        {
            var packet = BuildPacket(0, payload);
            await socket.SendAsync(packet, packet.Length, _serverMedia!);
            await Task.Delay(20);
        }
    }

    /// <summary>Sends a re-INVITE that moves the media address and port, then ACKs it.</summary>
    public async Task<SIPResponse> ReInviteWithMediaAddressAsync(string address, int port, int timeoutMs = 8000)
    {
        _inviteResponse = new TaskCompletionSource<SIPResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reInvite = BuildInvite(true, "a=sendrecv", null, 101, address, port);
        await _transport.SendRequestAsync(reInvite);

        var response = await WaitAsync(_inviteResponse.Task, timeoutMs);
        if (response.Status == SIPResponseStatusCodesEnum.Ok)
        {
            _serverTag = response.Header.To?.ToTag;
            await SendAckAsync(false);
        }

        return response;
    }

    private string BuildSdp(
        string direction,
        string[]? codecs,
        int telephoneEventPayloadType,
        string? sdpAddress = null,
        int? sdpPort = null)
    {
        codecs ??= new[] { "PCMU", "PCMA" };
        var payloadTypes = new List<int>();
        var map = new System.Text.StringBuilder();
        foreach (var codec in codecs)
        {
            var payloadType = codec switch
            {
                "PCMA" => 8,
                "G722" => 9,
                _ => 0,
            };
            if (!payloadTypes.Contains(payloadType))
            {
                payloadTypes.Add(payloadType);
                map.Append($"a=rtpmap:{payloadType} {codec}/8000\r\n");
            }
        }

        payloadTypes.Add(telephoneEventPayloadType);

        return
            "v=0\r\n" +
            $"o=- {Random.Shared.Next(1, int.MaxValue)} 1 IN IP4 {_address}\r\n" +
            "s=caller\r\n" +
            $"c=IN IP4 {sdpAddress ?? _rtpAddress.ToString()}\r\n" +
            "t=0 0\r\n" +
            $"m=audio {sdpPort ?? _rtpPort} RTP/AVP {string.Join(' ', payloadTypes)}\r\n" +
            map +
            $"a=rtpmap:{telephoneEventPayloadType} telephone-event/8000\r\n" +
            $"a=fmtp:{telephoneEventPayloadType} 0-16\r\n" +
            direction + "\r\n";
    }

    private void ApplyServerSdp(string? sdp)
    {
        if (string.IsNullOrWhiteSpace(sdp))
        {
            return;
        }

        string? addressText = null;
        int? port = null;
        foreach (var raw in sdp.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("c=IN IP4 ", StringComparison.OrdinalIgnoreCase))
            {
                addressText = line["c=IN IP4 ".Length..].Trim();
            }
            else if (line.StartsWith("m=audio ", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && int.TryParse(parts[1], out var parsedPort))
                {
                    port = parsedPort;
                }
            }
        }

        if (port is null or <= 0)
        {
            return;
        }

        var address = addressText != null && IPAddress.TryParse(addressText, out var parsed) ? parsed : _address;
        _serverMedia = new IPEndPoint(address, port.Value);
    }

    private byte[] BuildEventPacket(int keyEvent, int duration, bool end)
    {
        var packet = BuildPacket(101, new byte[]
        {
            (byte)keyEvent,
            (byte)((end ? 0x80 : 0x00) | 10),
            (byte)(duration >> 8),
            (byte)duration,
        });
        return packet;
    }

    private byte[] BuildPacket(byte payloadType, byte[] payload)
    {
        var packet = new byte[12 + payload.Length];
        packet[0] = 0x80;
        packet[1] = payloadType;
        packet[2] = (byte)(_sequence >> 8);
        packet[3] = (byte)_sequence;
        packet[4] = (byte)(_timestamp >> 24);
        packet[5] = (byte)(_timestamp >> 16);
        packet[6] = (byte)(_timestamp >> 8);
        packet[7] = (byte)_timestamp;
        packet[8] = 0x11;
        packet[9] = 0x22;
        packet[10] = 0x33;
        packet[11] = 0x44;
        Array.Copy(payload, 0, packet, 12, payload.Length);
        _sequence++;
        return packet;
    }

    private async Task ReceiveRtpAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var result = await _rtp.ReceiveAsync(_cts.Token).ConfigureAwait(false);
                if (result.Buffer.Length < 12)
                {
                    continue;
                }

                Interlocked.Increment(ref _rtpPacketsReceived);

                var receivedPayloadType = result.Buffer[1] & 0x7F;
                lock (_sync)
                {
                    _payloadTypeCounts[receivedPayloadType] =
                        (_payloadTypeCounts.TryGetValue(receivedPayloadType, out var count) ? count : 0) + 1;

                    if (result.Buffer.Length > 12)
                    {
                        var first = result.Buffer[12];
                        _payloadByteCounts[first] =
                            (_payloadByteCounts.TryGetValue(first, out var seen) ? seen : 0) + 1;
                    }

                    var buffer = result.Buffer;
                    _packets.Add(new RtpPacketInfo(
                        (byte)receivedPayloadType,
                        (ushort)((buffer[2] << 8) | buffer[3]),
                        ((uint)buffer[4] << 24) | ((uint)buffer[5] << 16) | ((uint)buffer[6] << 8) | buffer[7],
                        (buffer[1] & 0x80) != 0,
                        buffer.Length - 12,
                        buffer.Length > 12 ? buffer[12] : (byte)0));
                }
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
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _transport.Shutdown();
            _transport.Dispose();
        }
        catch (Exception)
        {
        }

        try
        {
            _rtp.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        _cts.Dispose();
    }
}
