using System.Net;
using System.Net.Sockets;
using NovaIvr.SipTest;
using SIPSorcery.SIP;

namespace NovaIvr.SipTest.Tests;

/// <summary>A SIPSorcery caller for the tests. Sends SIP over UDP on the loopback and sends/receives RTP.</summary>
internal sealed class TestSipCaller : IDisposable
{
    private readonly SIPTransport _transport;
    private readonly UdpClient _rtp;
    private readonly IPAddress _address;
    private readonly int _rtpPort;
    private readonly SIPURI _serverUri;
    private readonly SIPURI _localUri;
    private readonly string _fromTag = $"caller{Guid.NewGuid():N}"[..12];
    private TaskCompletionSource<SIPResponse> _inviteResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<SIPResponse> _optionsResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _byeReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private readonly List<string> _keys = new();
    private readonly Dictionary<int, int> _payloadTypeCounts = new();
    private readonly object _sync = new();
    private readonly string _number;

    private IPEndPoint? _serverMedia;
    private string? _serverTag;
    private int _cseq;
    private int _lastInviteCSeq;
    private ushort _sequence = 1000;
    private uint _timestamp;
    private int _rtpPacketsReceived;

    public TestSipCaller(IPEndPoint serverEndPoint, string number = "888", string localAddress = "127.0.0.1")
    {
        _number = number;
        _address = IPAddress.Parse(localAddress);
        var sipPort = FreeUdpPort(_address);
        _rtpPort = FreeUdpPort(_address);
        _rtp = new UdpClient(new IPEndPoint(_address, _rtpPort));
        _transport = new SIPTransport();
        _transport.AddSIPChannel(new SIPUDPChannel(new IPEndPoint(_address, sipPort)));
        _transport.SIPTransportRequestReceived += OnRequestAsync;
        _transport.SIPTransportResponseReceived += OnResponseAsync;
        _serverUri = SIPURI.ParseSIPURI($"sip:{number}@{serverEndPoint.Address}:{serverEndPoint.Port}");
        _localUri = SIPURI.ParseSIPURI($"sip:{_number}@{_address}:{sipPort}");
        _ = Task.Run(ReceiveRtpAsync);
    }

    public string CallId { get; } = Guid.NewGuid().ToString("N");

    public int RtpPacketsReceived => Volatile.Read(ref _rtpPacketsReceived);

    public int PacketsWithPayloadType(int payloadType)
    {
        lock (_sync)
        {
            return _payloadTypeCounts.TryGetValue(payloadType, out var count) ? count : 0;
        }
    }

    public bool ByeReceived => _byeReceived.Task.IsCompleted;

    public static int FreeUdpPort(IPAddress address)
    {
        using var probe = new UdpClient(new IPEndPoint(address, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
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

    /// <summary>Sends one RFC 4733 key press: several packets of the same event, the last one with the end bit.</summary>
    public async Task SendKeyAsync(char digit)
    {
        var keyEvent = digit switch
        {
            >= '0' and <= '9' => digit - '0',
            '*' => 10,
            '#' => 11,
            _ => throw new ArgumentOutOfRangeException(nameof(digit)),
        };

        for (var i = 0; i < 4; i++)
        {
            var packet = BuildEventPacket(keyEvent, 160 * (i + 1), i == 3);
            _rtp.Send(packet, packet.Length, _serverMedia!);
            _timestamp += 160;
            await Task.Delay(30);
        }
    }

    private SIPRequest BuildInvite(bool withOffer, string direction, string[]? codecs, int telephoneEventPayloadType)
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
            invite.Body = BuildSdp(direction, codecs, telephoneEventPayloadType);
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

    private string BuildSdp(string direction, string[]? codecs, int telephoneEventPayloadType)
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
            $"c=IN IP4 {_address}\r\n" +
            "t=0 0\r\n" +
            $"m=audio {_rtpPort} RTP/AVP {string.Join(' ', payloadTypes)}\r\n" +
            map +
            $"a=rtpmap:{telephoneEventPayloadType} telephone-event/8000\r\n" +
            $"a=fmtp:{telephoneEventPayloadType} 0-16\r\n" +
            direction + "\r\n";
    }

    private void ApplyServerSdp(string? sdp)
    {
        var offer = SdpHelper.Parse(sdp);
        if (offer == null || offer.MediaPort <= 0)
        {
            return;
        }

        var address = IPAddress.TryParse(offer.ConnectionAddress, out var parsed) ? parsed : _address;
        _serverMedia = new IPEndPoint(address, offer.MediaPort);
    }

    private byte[] BuildEventPacket(int keyEvent, int duration, bool end)
    {
        var packet = new byte[16];
        packet[0] = 0x80;
        packet[1] = 101;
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
        packet[12] = (byte)keyEvent;
        packet[13] = (byte)((end ? 0x80 : 0x00) | 10);
        packet[14] = (byte)(duration >> 8);
        packet[15] = (byte)duration;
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

        _rtp.Dispose();
        _cts.Dispose();
    }
}
