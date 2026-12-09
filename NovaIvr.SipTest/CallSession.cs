using System.Net;
using System.Net.Sockets;
using SIPSorcery.SIP;

namespace NovaIvr.SipTest;

/// <summary>One inbound call. Answers, plays the prompt, logs keys, hangs up.</summary>
public sealed class CallSession : IDisposable
{
    private const int FrameMilliseconds = 20;
    private const int SamplesPerFrame = 160;
    private const byte OurTelephoneEventPayloadType = 101;

    private readonly SIPTransport _transport;
    private readonly SipTestSettings _settings;
    private readonly SipTraceLogger _log;
    private readonly SIPRequest _invite;
    private readonly IPEndPoint _remoteSip;
    private readonly IPAddress _bindAddress;
    private readonly short[] _prompt;
    private readonly CallRecord _record = new();
    private readonly TaskCompletionSource<bool> _ackReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _byeAnswered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private readonly object _sync = new();
    private readonly string _localTag = $"nova{Guid.NewGuid():N}"[..12];
    private readonly uint _ssrc = (uint)Random.Shared.Next(1, int.MaxValue);

    private RtpSession? _rtp;
    private SIPResponse? _okResponse;
    private int _localCSeq;
    private bool _weSentOffer;
    private bool _ended;
    private bool _held;
    private bool _mediaStarted;
    private byte _payloadType = 0;
    private byte _telephoneEventPayloadType = 255;
    private ushort _sequence = (ushort)Random.Shared.Next(1, 30000);
    private uint _timestamp = (uint)Random.Shared.Next(1, 100000);
    private int _promptOffset;
    private short[]? _tone;
    private int _toneOffset;
    private bool _hangUpAfterTone;
    private int _currentKeyEvent = -1;
    private long _packetsSent;
    private long _packetsReceived;
    private bool _firstPacketLogged;
    private bool _firstKeyEventLogged;
    private bool _finished;
    private Task? _runTask;

    public CallSession(SIPTransport transport, SipTestSettings settings, SipTraceLogger log, short[] prompt, SIPRequest invite, IPEndPoint remoteSip)
    {
        _transport = transport;
        _settings = settings;
        _log = log;
        _prompt = prompt;
        _invite = invite;
        _remoteSip = remoteSip;
        _bindAddress = SipTestServer.ResolveBindAddress(settings.ListenIp);
    }

    public CallRecord Record => _record;

    public string CallId => _record.CallId;

    public IPEndPoint RemoteSip => _remoteSip;

    public void Start()
    {
        _record.CallId = _invite.Header.CallId ?? "(none)";
        _record.Caller = _invite.Header.From?.FromURI?.User ?? _remoteSip.Address.ToString();
        _record.Called = _invite.Header.To?.ToURI?.User ?? "";
        _record.InviteHadSdp = !string.IsNullOrWhiteSpace(_invite.Body);
        _record.StartedAt = DateTimeOffset.Now;
        _runTask = Task.Run(RunAsync);
    }

    public bool IsSameDialog(SIPRequest request)
        => string.Equals(request.Header.CallId, _record.CallId, StringComparison.Ordinal);

    private async Task RunAsync()
    {
        try
        {
            _log.Trace($"[{_record.CallId}] INVITE from {_record.Caller} to {_record.Called}. INVITE had SDP: {_record.InviteHadSdp}.");
            SendTrying();

            SdpAudioOffer? offer = null;
            if (_record.InviteHadSdp)
            {
                offer = SdpHelper.Parse(_invite.Body);
                if (offer == null || (!offer.HasPcmu && !offer.HasPcma))
                {
                    _log.Trace($"[{_record.CallId}] the offer has no PCMU or PCMA. Replying 488 Not Acceptable Here.");
                    await SendSimpleResponseAsync(_invite, SIPResponseStatusCodesEnum.NotAcceptableHere);
                    Finish("no supported codec in the offer");
                    return;
                }
            }

            BindRtp();
            ApplyOffer(offer);
            StartMediaReceive();

            _okResponse = BuildOk(BuildOurSdp());
            _log.Trace($"[{_record.CallId}] -> 200 OK. Codec {_record.Codec}, telephone-event offered: {_record.TelephoneEventOffered}.");
            await _transport.SendResponseAsync(_okResponse);

            await WaitForAckAsync();
            if (!_ackReceived.Task.IsCompleted)
            {
                Finish("no ACK from the caller");
                return;
            }

            StartMedia();
            await MediaLoopAsync();
        }
        catch (SipTestConfigurationException ex)
        {
            _log.Trace($"[{_record.CallId}] cannot handle the call: {ex.Message}");
            try
            {
                await SendSimpleResponseAsync(_invite, SIPResponseStatusCodesEnum.InternalServerError);
            }
            catch (Exception)
            {
            }

            Finish("error: " + ex.Message);
        }
        catch (Exception ex)
        {
            _log.Trace($"[{_record.CallId}] call failed: {ex.GetType().Name}: {ex.Message}");
            Finish("error: " + ex.Message);
        }
    }

    private void BindRtp()
    {
        SocketException? last = null;
        for (var port = _settings.RtpPortStart; port <= _settings.RtpPortEnd; port++)
        {
            try
            {
                _rtp = new RtpSession(_bindAddress, port);
                return;
            }
            catch (SocketException ex)
            {
                last = ex;
            }
        }

        throw new SipTestConfigurationException(
            $"no free UDP port in the RTP range {_settings.RtpPortStart}-{_settings.RtpPortEnd}" +
            (last != null ? $" ({last.Message})" : "") + ". Change rtpPortStart and rtpPortEnd.");
    }

    private void ApplyOffer(SdpAudioOffer? offer)
    {
        if (offer == null)
        {
            // Delayed offer: our 200 OK carries the offer. PCMU and telephone-event 101.
            _weSentOffer = true;
            _payloadType = 0;
            _telephoneEventPayloadType = OurTelephoneEventPayloadType;
            _record.Codec = "PCMU";
            _record.TelephoneEventOffered = true;
            _record.TelephoneEventPayloadType = OurTelephoneEventPayloadType;
            return;
        }

        if (offer.HasPcmu)
        {
            _payloadType = 0;
            _record.Codec = "PCMU";
        }
        else
        {
            _payloadType = 8;
            _record.Codec = "PCMA";
        }

        _record.TelephoneEventOffered = offer.TelephoneEventPayloadType >= 0;
        _record.TelephoneEventPayloadType = offer.TelephoneEventPayloadType;
        if (offer.TelephoneEventPayloadType >= 0)
        {
            _telephoneEventPayloadType = (byte)offer.TelephoneEventPayloadType;
        }

        _held = offer.SendOnly || offer.Inactive;
        if (_held)
        {
            _record.AddReInvite("the INVITE asked for hold or inactive");
        }

        var address = IPAddress.TryParse(offer.ConnectionAddress, out var parsed) ? parsed : _remoteSip.Address;
        _rtp!.SetRemote(new IPEndPoint(address, offer.MediaPort));
    }

    private void StartMediaReceive()
    {
        _rtp!.StartReceiving(OnRtpPacket, _remoteSip.Address);
    }

    private void StartMedia()
    {
        lock (_sync)
        {
            if (_mediaStarted)
            {
                return;
            }

            _mediaStarted = true;
        }

        _ = HangUpAfterMaxSecondsAsync();
        _log.Trace($"[{_record.CallId}] call answered. Playing the prompt.");
    }

    private async Task MediaLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            var frame = NextFrame();
            if (frame != null && !_held)
            {
                SendAudio(frame);
            }

            try
            {
                await Task.Delay(FrameMilliseconds, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private short[]? NextFrame()
    {
        var frame = new short[SamplesPerFrame];

        if (_promptOffset < _prompt.Length)
        {
            var take = Math.Min(SamplesPerFrame, _prompt.Length - _promptOffset);
            Array.Copy(_prompt, _promptOffset, frame, 0, take);
            _promptOffset += take;
            return frame;
        }

        if (_tone != null)
        {
            if (_toneOffset < _tone.Length)
            {
                var take = Math.Min(SamplesPerFrame, _tone.Length - _toneOffset);
                Array.Copy(_tone, _toneOffset, frame, 0, take);
                _toneOffset += take;
                return frame;
            }

            _tone = null;
            if (_hangUpAfterTone)
            {
                _ = HangUpAsync("the caller pressed #");
                return null;
            }
        }

        return frame;
    }

    private void SendAudio(short[] samples)
    {
        var payload = new byte[samples.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            payload[i] = _payloadType == 8
                ? PromptAudio.LinearToALaw(samples[i])
                : PromptAudio.LinearToMuLaw(samples[i]);
        }

        var packet = BuildRtpPacket(_payloadType, payload);
        _rtp?.Send(packet);
        Interlocked.Increment(ref _packetsSent);
        _timestamp += (uint)samples.Length;
    }

    private byte[] BuildRtpPacket(byte payloadType, byte[] payload)
    {
        var packet = new byte[12 + payload.Length];
        packet[0] = 0x80;
        packet[1] = (byte)(payloadType & 0x7F);
        packet[2] = (byte)(_sequence >> 8);
        packet[3] = (byte)_sequence;
        packet[4] = (byte)(_timestamp >> 24);
        packet[5] = (byte)(_timestamp >> 16);
        packet[6] = (byte)(_timestamp >> 8);
        packet[7] = (byte)_timestamp;
        packet[8] = (byte)(_ssrc >> 24);
        packet[9] = (byte)(_ssrc >> 16);
        packet[10] = (byte)(_ssrc >> 8);
        packet[11] = (byte)_ssrc;
        Array.Copy(payload, 0, packet, 12, payload.Length);
        _sequence++;
        return packet;
    }

    private void OnRtpPacket(byte[] packet)
    {
        if (packet.Length < 12)
        {
            return;
        }

        Interlocked.Increment(ref _packetsReceived);

        if (!_firstPacketLogged)
        {
            _firstPacketLogged = true;
            _log.Trace($"[{_record.CallId}] first RTP packet received, {packet.Length} bytes, payload type {packet[1] & 0x7F}.");
        }

        if (_telephoneEventPayloadType == 255)
        {
            return;
        }

        if ((packet[1] & 0x7F) != _telephoneEventPayloadType || packet.Length < 16)
        {
            return;
        }

        var payload = packet.AsSpan(12);
        var keyEvent = payload[0];
        var endOfEvent = (payload[1] & 0x80) != 0;

        if (!_firstKeyEventLogged)
        {
            _firstKeyEventLogged = true;
            _log.Trace($"[{_record.CallId}] first RFC 4733 telephone-event received: event {keyEvent}.");
        }

        if (_currentKeyEvent != keyEvent)
        {
            _currentKeyEvent = keyEvent;
            HandleKey(keyEvent);
        }

        if (endOfEvent)
        {
            _currentKeyEvent = -1;
        }
    }

    private void HandleKey(int keyEvent)
    {
        var digit = keyEvent switch
        {
            >= 0 and <= 9 => ((char)('0' + keyEvent)).ToString(),
            10 => "*",
            11 => "#",
            _ => null,
        };

        if (digit == null)
        {
            _log.Trace($"[{_record.CallId}] key event {keyEvent} is not a digit. Ignored.");
            return;
        }

        _record.AddDigit(digit);
        _log.Trace($"[{_record.CallId}] key pressed: {digit}");

        if (digit == "#")
        {
            _log.Trace($"[{_record.CallId}] digits collected: {_record.DigitsText}. Playing a tone, then hanging up.");
            _tone = PromptAudio.AckTone();
            _toneOffset = 0;
            _hangUpAfterTone = true;
        }
    }

    private async Task HangUpAfterMaxSecondsAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(_settings.MaxCallSeconds), _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await HangUpAsync($"the call reached maxCallSeconds ({_settings.MaxCallSeconds} s)");
    }

    private async Task WaitForAckAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(32);
        while (!_ackReceived.Task.IsCompleted && DateTime.UtcNow < deadline)
        {
            var finished = await Task.WhenAny(_ackReceived.Task, Task.Delay(500)).ConfigureAwait(false);
            if (finished == _ackReceived.Task)
            {
                return;
            }

            if (_okResponse != null && !_ended)
            {
                await _transport.SendResponseAsync(_okResponse);
            }
        }
    }

    public void OnAck(SIPRequest ack)
    {
        _log.Trace($"[{_record.CallId}] <- ACK");

        if (_weSentOffer && !string.IsNullOrWhiteSpace(ack.Body))
        {
            var answer = SdpHelper.Parse(ack.Body);
            if (answer != null && answer.MediaPort > 0)
            {
                var address = IPAddress.TryParse(answer.ConnectionAddress, out var parsed) ? parsed : _remoteSip.Address;
                _rtp?.SetRemote(new IPEndPoint(address, answer.MediaPort));
            }

            if (answer != null && answer.TelephoneEventPayloadType >= 0)
            {
                _telephoneEventPayloadType = (byte)answer.TelephoneEventPayloadType;
                _record.TelephoneEventOffered = true;
                _record.TelephoneEventPayloadType = answer.TelephoneEventPayloadType;
            }

            if (answer != null && !answer.HasPcmu && answer.HasPcma)
            {
                _payloadType = 8;
                _record.Codec = "PCMA";
            }

            _log.Trace($"[{_record.CallId}] the ACK carried the SDP answer. Codec {_record.Codec}, telephone-event {(_telephoneEventPayloadType == 255 ? "not offered" : $"pt {_telephoneEventPayloadType}")}.");
        }

        _ackReceived.TrySetResult(true);
    }

    public async Task OnReInviteAsync(SIPRequest reInvite)
    {
        var offer = SdpHelper.Parse(reInvite.Body);
        if (offer != null)
        {
            if (offer.Inactive)
            {
                _held = true;
                _record.AddReInvite("hold (inactive)");
                _log.Trace($"[{_record.CallId}] <- re-INVITE: hold (inactive). Audio paused.");
            }
            else if (offer.SendOnly)
            {
                _held = true;
                _record.AddReInvite("hold (sendonly)");
                _log.Trace($"[{_record.CallId}] <- re-INVITE: hold (sendonly). Audio paused.");
            }
            else
            {
                if (_held)
                {
                    _record.AddReInvite("resume (sendrecv)");
                    _log.Trace($"[{_record.CallId}] <- re-INVITE: resume. Audio continues.");
                }
                else
                {
                    _record.AddReInvite("session refresh (sendrecv)");
                    _log.Trace($"[{_record.CallId}] <- re-INVITE: session refresh. Audio continues.");
                }

                _held = false;
            }

            if (offer.MediaPort > 0 && IPAddress.TryParse(offer.ConnectionAddress, out var address))
            {
                _rtp?.SetRemote(new IPEndPoint(address, offer.MediaPort));
            }
        }

        var response = SIPResponse.GetResponse(reInvite, SIPResponseStatusCodesEnum.Ok, null);
        response.Header.To.ToTag = _localTag;
        response.Header.Contact = new List<SIPContactHeader>
        {
            new(null, new SIPURI(SIPSchemesEnum.sip, _bindAddress, _settings.SipPort)),
        };
        response.Header.ContentType = "application/sdp";
        response.Body = BuildOurSdp(_held ? "a=sendonly" : null);
        await _transport.SendResponseAsync(response);
    }

    public async Task OnCallerHangUpAsync()
    {
        await HangUpAsync("the caller hung up", sendBye: false);
    }

    public async Task OnCancelAsync()
    {
        await HangUpAsync("the caller cancelled the call", sendBye: false);
    }

    public void OnByeResponse()
    {
        _byeAnswered.TrySetResult(true);
    }

    private async Task HangUpAsync(string reason, bool sendBye = true)
    {
        lock (_sync)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
        }

        _log.Trace($"[{_record.CallId}] hanging up: {reason}");

        if (sendBye && _ackReceived.Task.IsCompleted)
        {
            await SendByeAsync();
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        Finish(reason);
    }

    private async Task SendByeAsync()
    {
        var contact = _remoteSip;
        var remoteUri = _invite.Header.Contact?.FirstOrDefault()?.ContactURI
                        ?? new SIPURI(SIPSchemesEnum.sip, contact.Address, contact.Port);
        var localUri = new SIPURI(SIPSchemesEnum.sip, _bindAddress, _settings.SipPort);

        var bye = SIPRequest.GetRequest(SIPMethodsEnum.BYE, remoteUri);
        bye.Header.From = new SIPFromHeader(null, localUri, _localTag);
        bye.Header.To = new SIPToHeader(null, _invite.Header.From?.FromURI ?? localUri, _invite.Header.From?.FromTag);
        bye.Header.CallId = _record.CallId;
        bye.Header.CSeq = Interlocked.Increment(ref _localCSeq);
        bye.Header.MaxForwards = 70;
        bye.Header.Contact = new List<SIPContactHeader> { new(null, localUri) };

        for (var attempt = 0; attempt < 3; attempt++)
        {
            _log.Trace($"[{_record.CallId}] -> BYE");
            await _transport.SendRequestAsync(bye);
            var answered = await Task.WhenAny(_byeAnswered.Task, Task.Delay(500)).ConfigureAwait(false);
            if (answered == _byeAnswered.Task)
            {
                _log.Trace($"[{_record.CallId}] <- 200 OK to BYE");
                return;
            }
        }
    }

    /// <summary>Our SDP names the codec and telephone-event payload type we negotiated with the caller.</summary>
    private string BuildOurSdp(string? direction = null)
    {
        var telephoneEventPayloadType = _telephoneEventPayloadType == 255
            ? OurTelephoneEventPayloadType
            : _telephoneEventPayloadType;

        return SdpHelper.Build(
            _settings.MediaIp,
            _rtp?.LocalPort ?? 0,
            _payloadType,
            _payloadType == 8 ? "PCMA" : "PCMU",
            telephoneEventPayloadType,
            direction);
    }

    private SIPResponse BuildOk(string sdp)
    {
        var response = SIPResponse.GetResponse(_invite, SIPResponseStatusCodesEnum.Ok, null);
        response.Header.To.ToTag = _localTag;
        response.Header.Contact = new List<SIPContactHeader>
        {
            new(null, new SIPURI(SIPSchemesEnum.sip, _bindAddress, _settings.SipPort)),
        };
        response.Header.ContentType = "application/sdp";
        response.Body = sdp;
        return response;
    }

    private void SendTrying()
    {
        var trying = SIPResponse.GetResponse(_invite, SIPResponseStatusCodesEnum.Trying, null);
        _log.Trace($"[{_record.CallId}] -> 100 Trying");
        _ = _transport.SendResponseAsync(trying);
    }

    private Task SendSimpleResponseAsync(SIPRequest request, SIPResponseStatusCodesEnum code)
    {
        var response = SIPResponse.GetResponse(request, code, null);
        return _transport.SendResponseAsync(response);
    }

    private void Finish(string reason)
    {
        lock (_sync)
        {
            if (_finished)
            {
                return;
            }

            _finished = true;
        }

        _record.EndReason = reason;
        _record.EndedAt = DateTimeOffset.Now;
        _record.RtpPacketsSent = Interlocked.Read(ref _packetsSent);
        _record.RtpPacketsReceived = Interlocked.Read(ref _packetsReceived);
        _log.Trace($"[{_record.CallId}] call ended: {reason}");
        _log.Trace(_record.Summary());
        _rtp?.Dispose();
        _server?.OnCallFinished(this);
    }

    private SipTestServer? _server;

    internal void AttachServer(SipTestServer server) => _server = server;

    public void Dispose()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _rtp?.Dispose();
        _cts.Dispose();
    }
}
