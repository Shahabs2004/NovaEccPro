using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using SIPSorcery.SIP;

namespace NovaIvr.Telephony;

/// <summary>
/// One inbound call. Answers, plays the test tone or a prompt, counts key events, and ends on BYE,
/// on CANCEL or after the maximum call length. Each call has its own RTP socket.
/// </summary>
internal sealed class CallSession : IDisposable, IPromptMediaSink, IAudioInput, ICallMedia
{
    private const int FrameMilliseconds = 20;
    private const int SamplesPerFrame = 160;
    private const byte DefaultTelephoneEventPayloadType = 101;

    private readonly SIPTransport _transport;
    private readonly SipTestSettings _settings;
    private readonly SipLog _log;
    private readonly PromptLibrary _prompts;
    private readonly PromptPlayer _player;
    private readonly IKeyInput _keyInput;
    private readonly SIPRequest _invite;
    private readonly IPEndPoint _remoteSip;
    private readonly IPAddress _bindAddress;
    private readonly CallRecord _record = new();
    private readonly TaskCompletionSource<bool> _ackReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _byeAnswered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private readonly object _sync = new();
    private readonly object _dtmfSync = new();
    private readonly string _localTag = $"nova{Guid.NewGuid():N}"[..12];
    private readonly uint _ssrc = (uint)Random.Shared.Next(1, int.MaxValue);

    private RtpSession? _rtp;
    private RtcpSession? _rtcp;
    private SIPResponse? _okResponse;
    private int _localCSeq;
    private bool _weSentOffer;
    private bool _ended;
    private bool _held;
    private bool _mediaStarted;
    private volatile bool _recordingActive;
    private int _greetingIgnoredKeys;
    private bool _sendPcmu = true;
    private bool _sendPcma;
    private byte _payloadType;
    private byte _telephoneEventPayloadType = 255;
    private ushort _sequence = (ushort)Random.Shared.Next(1, 30000);
    private uint _timestamp = (uint)Random.Shared.Next(1, 100000);
    private int _toneOffset;
    private int _lastKeyEvent = -1;
    private uint _lastKeyTimestamp;
    private long _packetsSent;
    private long _packetsReceived;
    private long _packetsIgnored;
    private long _audioPacketsDropped;
    private readonly Channel<AudioPacket> _audioChannel = Channel.CreateBounded<AudioPacket>(new BoundedChannelOptions(500)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = false,
        SingleWriter = true,
    });
    private readonly AudioPacketQueue _audioQueue;
    private long _socketResets;
    private bool _firstPacketLogged;
    private bool _firstIgnoredLogged;
    private bool _firstResetLogged;
    private bool _firstRtcpErrorLogged;
    private bool _finished;
    private Task? _mediaLoopTask;
    private SipTestServer? _server;
    private ICallHandler? _callHandler;

    public CallSession(
        SIPTransport transport,
        SipTestSettings settings,
        SipLog log,
        PromptLibrary prompts,
        SIPRequest invite,
        IPEndPoint remoteSip)
    {
        _transport = transport;
        _settings = settings;
        _log = log;
        _prompts = prompts;
        _invite = invite;
        _remoteSip = remoteSip;
        _bindAddress = SipTestServer.ResolveBindAddress(settings.ListenIp);
                _player = new PromptPlayer(prompts, this);
        _keyInput = new KeyInput(TimeProvider.System);
        _audioQueue = new AudioPacketQueue(_audioChannel);
    }

    public CallRecord Record => _record;

    public string CallId => _record.CallId;

    public IPEndPoint RemoteSip => _remoteSip;

    internal void AttachServer(SipTestServer server) => _server = server;

    public void Start()
    {
        _record.CallId = _invite.Header.CallId ?? "(none)";
        _record.Caller = _invite.Header.From?.FromURI?.User ?? _remoteSip.Address.ToString();
        _record.Called = _invite.Header.To?.ToURI?.User ?? "";
        _record.InviteHadSdp = !string.IsNullOrWhiteSpace(_invite.Body);
        _callHandler = _server?.CallHandler;
        _record.MediaMode = _callHandler != null ? "Workflow" : _settings.MediaMode;
        _record.LogKeyValues = _settings.LogKeyValues;
        _record.StartedAt = DateTimeOffset.Now;
        _ = Task.Run(RunAsync);
    }

    public bool IsSameDialog(SIPRequest request)
        => string.Equals(request.Header.CallId, _record.CallId, StringComparison.Ordinal);

    private async Task RunAsync()
    {
        try
        {
            _log.Info(
                $"[{_record.CallId}] INVITE from {_record.Caller} to {_record.Called}. " +
                $"Peer {_remoteSip.Address}. INVITE had SDP: {_record.InviteHadSdp}.");

            SendTrying();

            SdpAudioOffer? offer = null;
            if (_record.InviteHadSdp)
            {
                offer = SdpHelper.Parse(_invite.Body);
                if (offer == null || (!offer.HasPcmu && !offer.HasPcma))
                {
                    _log.Warn($"[{_record.CallId}] the offer has no PCMU or PCMA. Replying 488 Not Acceptable Here.");
                    await SendSimpleResponseAsync(_invite, SIPResponseStatusCodesEnum.NotAcceptableHere);
                    Finish("no G.711 codec in the offer");
                    return;
                }
            }

            BindRtp();
            ApplyOffer(offer);
            StartMediaReceive();

            _okResponse = BuildOk(BuildOurSdp());
            _log.Info($"[{_record.CallId}] -> 200 OK. Codec {_record.Codec}, telephone-event offered: {_record.TelephoneEventOffered}.");
            await _transport.SendResponseAsync(_okResponse);

            await WaitForAckAsync();
            if (!_ackReceived.Task.IsCompleted)
            {
                Finish("no ACK from the caller");
                return;
            }

            StartMedia();
            _mediaLoopTask = MediaLoopAsync();
            await _mediaLoopTask;
        }
        catch (SipTestConfigurationException ex)
        {
            _log.Error($"[{_record.CallId}] cannot handle the call: {ex.Message}");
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
            _log.Error($"[{_record.CallId}] call failed: {ex.GetType().Name}: {ex.Message}");
            Finish("error: " + ex.Message);
        }
    }

    /// <summary>
    /// Opens one RTP socket and the RTCP socket on the next odd port. The ports are used as a pair,
    /// so the RTP port is always even. When either port cannot be bound, the RTP socket is released
    /// and the next pair is tried.
    /// </summary>
    private void BindRtp()
    {
        SocketException? last = null;
        var start = _settings.RtpPortStart % 2 == 0 ? _settings.RtpPortStart : _settings.RtpPortStart + 1;
        for (var port = start; port + 1 <= _settings.RtpPortEnd; port += 2)
        {
            RtpSession? rtp = null;
            try
            {
                rtp = new RtpSession(_bindAddress, port);
                var rtcp = new RtcpSession(_bindAddress, port + 1, OnRtcpError);
                _rtp = rtp;
                _rtcp = rtcp;
                _record.LocalRtpEndPoint = $"{_bindAddress}:{_rtp.LocalPort}";
                _log.Debug(
                    $"[{_record.CallId}] RTP port {_rtp.LocalPort} and RTCP port {_rtcp.LocalPort} " +
                    "are open for this call.");
                return;
            }
            catch (SocketException ex)
            {
                last = ex;
                rtp?.Dispose();
            }
        }

        throw new SipTestConfigurationException(
            $"no free UDP port pair for RTP and RTCP in the range {_settings.RtpPortStart}-{_settings.RtpPortEnd}" +
            (last != null ? $" ({last.Message})" : "") + ". Each call needs an even RTP port and the next odd port for RTCP. " +
            "Change rtpPortStart and rtpPortEnd, or end the calls that hold the ports.");
    }

    private void ApplyOffer(SdpAudioOffer? offer)
    {
        if (offer == null)
        {
            // Delayed offer: our 200 OK carries the offer. PCMU and PCMA, telephone-event 101.
            _weSentOffer = true;
            _sendPcmu = true;
            _sendPcma = true;
            _payloadType = 0;
            _telephoneEventPayloadType = DefaultTelephoneEventPayloadType;
            _record.Codec = "PCMU";
            _record.TelephoneEventOffered = true;
            _record.TelephoneEventPayloadType = DefaultTelephoneEventPayloadType;
            return;
        }

        _sendPcmu = offer.HasPcmu;
        _sendPcma = offer.HasPcma;
        _payloadType = _sendPcmu ? (byte)0 : (byte)8;
        _record.Codec = _sendPcmu ? "PCMU" : "PCMA";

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

        // A call that starts on hold must not play the prompt into the held call: hold it from the start.
        _player.IsPaused = _held;

        var address = IPAddress.TryParse(offer.ConnectionAddress, out var parsed) ? parsed : _remoteSip.Address;
        SetRemote(new IPEndPoint(address, offer.MediaPort));
        _log.Info(
            $"[{_record.CallId}] negotiated media address from the SDP: {_record.RemoteRtpEndPoint} " +
            $"(the SIP peer is {_remoteSip.Address}). RTP from other addresses is ignored.");
    }

    /// <summary>The media address of the caller. Read for every RTP packet, so a re-INVITE takes effect at once.</summary>
    private void SetRemote(IPEndPoint remote)
    {
        _rtp?.SetRemote(remote);
        _record.RemoteRtpEndPoint = remote.ToString();
    }

    private void StartMediaReceive() => _rtp!.StartReceiving(OnRtpPacket, OnRtpIgnored, OnRtpSocketReset, OnRtpSocketError);

    /// <summary>A Windows ICMP port unreachable after a send. It does not end the receive loop.</summary>
    private void OnRtpSocketReset()
    {
        Interlocked.Increment(ref _socketResets);
        if (_firstResetLogged)
        {
            return;
        }

        _firstResetLogged = true;
        _log.Warn(
            $"[{_record.CallId}] the RTP socket reported a connection reset, which is an ICMP port unreachable " +
            "from the address we send to. The receive loop continues. Further resets are counted but not logged.");
    }

    /// <summary>Any other socket error ends the receive loop. It is logged with the call id.</summary>
    private void OnRtpSocketError(SocketException ex)
    {
        _log.Error(
            $"[{_record.CallId}] the RTP receive loop stopped after a socket error: " +
            $"{ex.SocketErrorCode} ({ex.Message}).");
    }

    private void OnRtcpError(SocketException ex)
    {
        if (_firstRtcpErrorLogged)
        {
            return;
        }

        _firstRtcpErrorLogged = true;
        _log.Error(
            $"[{_record.CallId}] the RTCP receive loop stopped after a socket error: " +
            $"{ex.SocketErrorCode} ({ex.Message}). RTP is not affected.");
    }

    /// <summary>An RTP packet came from an address that the caller did not negotiate. Drop it and say so once.</summary>
    private void OnRtpIgnored(IPEndPoint source, IPAddress? negotiated)
    {
        Interlocked.Increment(ref _packetsIgnored);
        if (_firstIgnoredLogged)
        {
            return;
        }

        _firstIgnoredLogged = true;
        var expected = negotiated == null ? "no media address is negotiated yet" : $"the negotiated media address is {negotiated}";
        _log.Warn(
            $"[{_record.CallId}] ignored an RTP packet from {source} because {expected}. " +
            "Further packets from an unnegotiated address are counted but not logged.");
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
        var modeText =
            _callHandler != null ? "Workflow: a call handler runs the IVR flow."
            : _settings.PromptMedia ? $"Prompt: playing '{_settings.DemoPrompt}' once, then G.711 silence."
            : _settings.SilenceMedia ? "Silence: sending G.711 silence."
            : _settings.CollectMedia ? "Collect: collecting keypad digits."
            : _settings.RecordMedia ? "Record: recording the caller's voice."
            : _settings.DemoMedia ? "Demo: greeting, branch code, recording, goodbye."
            : "TestTone: playing the test tone.";
        _log.Info($"[{_record.CallId}] call answered. Media mode {modeText}");
    }

    private async Task MediaLoopAsync()
    {
        if (_callHandler != null)
        {
            await RunCallHandlerAsync(_callHandler).ConfigureAwait(false);
            return;
        }

        if (_settings.PromptMedia)
        {
            try
            {
                await PlayDemoPromptAsync();
            }
            catch (OperationCanceledException)
            {
                // The call ended during the prompt. The media loop ends below.
            }
            catch (Exception ex)
            {
                // A prompt must never end an answered call: log it and go on with silence.
                _record.PromptOutcome = "Failed";
                _record.PromptReason = $"{ex.GetType().Name}: {ex.Message}";
                _log.Error(
                    $"[{_record.CallId}] the prompt stopped with an unexpected error: {ex.GetType().Name}: {ex.Message} " +
                    "The call continues with silence.");
            }
        }

        if (_settings.RecordMedia)
        {
            try
            {
                await RunRecordingAsync();
            }
            catch (OperationCanceledException)
            {
                // The call ended during the recording. The media loop ends below.
            }
            catch (Exception ex)
            {
                _log.Error(
                    $"[{_record.CallId}] recording stopped with an unexpected error: {ex.GetType().Name}: {ex.Message} " +
                    "The call continues with silence.");
            }

            try
            {
                await PlayGoodbyePromptAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log.Error(
                    $"[{_record.CallId}] the goodbye prompt stopped with an unexpected error: {ex.GetType().Name}: {ex.Message} " +
                    "The call continues with silence.");
            }

            await EndAfterGoodbyeAsync();
        }

        if (_settings.CollectMedia)
        {
            try
            {
                await RunCollectionAsync();
            }
            catch (OperationCanceledException)
            {
                // The call ended during the collection. The media loop ends below.
            }
            catch (Exception ex)
            {
                _log.Error(
                    $"[{_record.CallId}] collection stopped with an unexpected error: {ex.GetType().Name}: {ex.Message} " +
                    "The call continues with silence.");
            }

            try
            {
                await PlayGoodbyePromptAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log.Error(
                    $"[{_record.CallId}] the goodbye prompt stopped with an unexpected error: {ex.GetType().Name}: {ex.Message} " +
                    "The call continues with silence.");
            }

            await EndAfterGoodbyeAsync();
        }

        if (_settings.DemoMedia)
        {
            try
            {
                await RunDemoAsync();
            }
            catch (OperationCanceledException)
            {
                // The call ended during the demo flow. The media loop ends below.
            }
            catch (Exception ex)
            {
                _log.Error(
                    $"[{_record.CallId}] the demo flow stopped with an unexpected error: {ex.GetType().Name}: {ex.Message} " +
                    "The call continues with silence.");
            }
        }

        var pacer = new FramePacer(TimeSpan.FromMilliseconds(FrameMilliseconds));
        while (!_cts.IsCancellationRequested)
        {
            if (_held)
            {
                pacer.Reset();
            }
            else if (_settings.SilenceMedia || _settings.PromptMedia || _settings.CollectMedia || _settings.RecordMedia || _settings.DemoMedia)
            {
                SendSilence();
            }
            else
            {
                SendAudio(ToneAudio.Generate(
                    _settings.ToneFrequency,
                    _settings.ToneOnMilliseconds,
                    _settings.ToneOffMilliseconds,
                    _toneOffset,
                    SamplesPerFrame));
                _toneOffset += SamplesPerFrame;
            }

            try
            {
                await pacer.WaitForNextFrameAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Runs the call handler once. A handler exception is logged without caller numbers or key
    /// values, then the call ends with BYE and the server keeps running. When the handler returns
    /// and the call is still active, the call ends with BYE after any hold and the hang-up delay.
    /// </summary>
    private async Task RunCallHandlerAsync(ICallHandler handler)
    {
        var context = new CallContext(this);
        try
        {
            await handler.HandleAsync(context, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // The caller hung up, or the call ended during the handler.
            return;
        }
        catch (Exception ex)
        {
            _log.Error(
                $"[{_record.CallId}] the call handler failed: {ex.GetType().Name}: {ex.Message}. The call ends.");
            if (!IsCallEnded)
            {
                await HangUpAsync("the call handler failed", sendBye: true, waitForMediaLoop: false)
                    .ConfigureAwait(false);
            }

            return;
        }

        if (IsCallEnded)
        {
            return;
        }

        try
        {
            if (IsHeld)
            {
                _log.Info($"[{_record.CallId}] the caller is on hold. The call ends when it resumes or the caller hangs up.");
                while (!IsCallEnded && IsHeld)
                {
                    await Task.Delay(50, _cts.Token).ConfigureAwait(false);
                }
            }

            if (IsCallEnded)
            {
                return;
            }

            if (_settings.HangUpDelayMilliseconds > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(_settings.HangUpDelayMilliseconds), _cts.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (IsCallEnded)
        {
            return;
        }

        await HangUpAsync("the IVR flow finished", waitForMediaLoop: false).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the demo flow: greeting, branch code, recording, goodbye. Each step stops at once when
    /// the caller hangs up, and a missing or broken prompt is logged and skipped.
    /// </summary>
    private async Task RunDemoAsync()
    {
        _record.DemoOutcome = "";

        // 1. Greeting: played to the end, keys do not interrupt it.
        try
        {
            await PlayDemoPromptAsync();
        }
        catch (OperationCanceledException)
        {
            _record.DemoOutcome = "CallerHungUp";
            return;
        }
        catch (Exception ex)
        {
            _log.Error(
                $"[{_record.CallId}] the greeting stopped with an unexpected error: {ex.GetType().Name}: {ex.Message} " +
                "The flow continues.");
        }

        if (IsCallEnded || _record.PromptOutcome == "CallEnded")
        {
            _record.DemoOutcome = "CallerHungUp";
            return;
        }

        // Discard any digits pressed during the greeting, but count and log them.
        var discardedGreetingKeys = _keyInput.Clear();
        _greetingIgnoredKeys = discardedGreetingKeys.Count;
        if (discardedGreetingKeys.Count > 0)
        {
            var valuePart = _settings.LogKeyValues ? $" Keys: {string.Concat(discardedGreetingKeys)}." : "";
            _log.Info($"[{_record.CallId}] {discardedGreetingKeys.Count} key(s) pressed during the greeting were discarded. Total ignored keys so far: {discardedGreetingKeys.Count}.{valuePart}");
        }

        // 2. Branch code.
        try
        {
            await RunCollectionAsync();
        }
        catch (OperationCanceledException)
        {
            _record.DemoOutcome = "CallerHungUp";
            return;
        }
        catch (Exception ex)
        {
            _log.Error(
                $"[{_record.CallId}] collection stopped with an unexpected error: {ex.GetType().Name}: {ex.Message} " +
                "The flow continues.");
        }

        if (IsCallEnded || _record.CollectOutcome == "CallEnded")
        {
            _record.DemoOutcome = "CallerHungUp";
            return;
        }

        if (_record.CollectOutcome != "Success")
        {
            _record.DemoOutcome = "NoBranchCode";
            await PlayGoodbyeAndHangUpAsync();
            return;
        }

        // 3. Recording, only on a successful branch code.
        try
        {
            await RunRecordingAsync();
        }
        catch (OperationCanceledException)
        {
            _record.DemoOutcome = "CallerHungUp";
            return;
        }
        catch (Exception ex)
        {
            _log.Error(
                $"[{_record.CallId}] recording stopped with an unexpected error: {ex.GetType().Name}: {ex.Message} " +
                "The flow continues.");
        }

        if (IsCallEnded || _record.RecordOutcome == "CallEnded")
        {
            _record.DemoOutcome = "CallerHungUp";
            return;
        }

        if (_record.RecordOutcome != "Success")
        {
            _record.DemoOutcome = "RecordingFailed";
        }
        else
        {
            _record.DemoOutcome = "Completed";
        }

        await PlayGoodbyeAndHangUpAsync();
    }

    /// <summary>Plays the goodbye prompt and runs the hang-up decision, unless the call already ended.</summary>
    private async Task PlayGoodbyeAndHangUpAsync()
    {
        try
        {
            await PlayGoodbyePromptAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.Error(
                $"[{_record.CallId}] the goodbye prompt stopped with an unexpected error: {ex.GetType().Name}: {ex.Message} " +
                "The call continues with silence.");
        }

        await EndAfterGoodbyeAsync();
    }

    /// <summary>
    /// Plays the demo prompt once. A missing or broken file never ends the call: the reason is logged
    /// and the call goes on with silence.
    /// </summary>
    private async Task PlayDemoPromptAsync()
    {
        var file = _settings.DemoPrompt;
        _record.PromptFile = file;

        PromptAudio audio;
        try
        {
            audio = _prompts.Load(file);
        }
        catch (PromptAudioException ex)
        {
            _record.PromptOutcome = "Failed";
            _record.PromptReason = ex.Message;
            _log.Error(
                $"[{_record.CallId}] prompt '{file}' cannot be played: {ex.Message} The call continues with silence.");
            return;
        }
        catch (Exception ex)
        {
            _record.PromptOutcome = "Failed";
            _record.PromptReason = $"{ex.GetType().Name}: {ex.Message}";
            _log.Error(
                $"[{_record.CallId}] prompt '{file}' cannot be played: {ex.GetType().Name}: {ex.Message} " +
                "The call continues with silence.");
            return;
        }

        _log.Info(
            $"[{_record.CallId}] prompt start: '{file}', {audio.Duration.TotalSeconds:F1} s, codec {_record.Codec}, " +
            $"{audio.Samples.Length} samples at 8 kHz mono 16-bit.");

        var result = await _player.PlayAsync(file, interruptOnKey: false, _cts.Token).ConfigureAwait(false);

        _record.PromptOutcome = result.Outcome.ToString();
        _record.PromptReason = result.Reason;
        _record.PromptFramesSent = result.FramesSent;
        _record.PromptMaxTimingErrorMilliseconds = result.MaxTimingErrorMilliseconds;
        _record.PromptAverageTimingErrorMilliseconds = result.AverageTimingErrorMilliseconds;

        var key = result.Outcome == PromptOutcome.InterruptedByKey ? $" (key '{result.Key}')" : "";
        _log.Info(
            $"[{_record.CallId}] prompt end: '{file}', outcome {result.Outcome}{key}, " +
            $"frames sent {result.FramesSent}, elapsed {result.Elapsed.TotalSeconds:F2} s, " +
            $"max timing error {result.MaxTimingErrorMilliseconds:F1} ms." +
            (result.Reason.Length > 0 && result.Outcome == PromptOutcome.Failed ? $" Reason: {result.Reason}" : ""));
    }

    /// <summary>Runs the digit collection and stores its result in the call record.</summary>
    private async Task RunCollectionAsync()
    {
        var collector = new DigitCollector(
            _player,
            _prompts,
            _keyInput,
            TimeProvider.System,
            _log,
            _record.CallId,
            _settings.LogKeyValues);

        var options = new DigitCollectorOptions
        {
            PromptFile = _settings.CollectPrompt,
            RetryPromptFile = _settings.CollectRetryPrompt,
            MinDigits = _settings.CollectMinDigits,
            MaxDigits = _settings.CollectMaxDigits,
            EndKey = string.IsNullOrEmpty(_settings.CollectEndKey) ? '\0' : _settings.CollectEndKey[0],
            AllowedDigits = "0123456789",
            InitialIgnoredKeyCount = _greetingIgnoredKeys,
            FirstDigitTimeoutSeconds = _settings.CollectFirstDigitTimeoutSeconds,
            InterDigitTimeoutSeconds = _settings.CollectInterDigitTimeoutSeconds,
            Retries = _settings.CollectRetries,
        };

        _log.Info($"[{_record.CallId}] collecting keypad digits.");

        var result = await collector.CollectAsync(options, _cts.Token);

        _record.CollectOutcome = result.Outcome.ToString();
        _record.CollectLastFailureReason = result.LastFailureReason;
        _record.CollectDigits = result.Digits;
        _record.CollectTerminatingKey = result.TerminatingKey;
        _record.CollectAttemptsUsed = result.AttemptsUsed;
        _record.CollectIgnoredKeyCount = result.IgnoredKeyCount;
        _record.CollectAttemptDetails = result.Attempts;
        _record.CollectTotalElapsedSeconds = result.TotalElapsed.TotalSeconds;

        if (_settings.LogKeyValues)
        {
            _log.Info(
                $"[{_record.CallId}] collection finished: outcome {result.Outcome}, " +
                $"attempts {result.AttemptsUsed}, digits '{result.Digits}', " +
                $"terminating key '{(result.TerminatingKey == '\0' ? "none" : result.TerminatingKey)}'.");
        }
        else
        {
            _log.Info(
                $"[{_record.CallId}] collection finished: outcome {result.Outcome}, " +
                $"attempts {result.AttemptsUsed}, {result.Digits.Length} digits, " +
                $"terminating key '{(result.TerminatingKey == '\0' ? "none" : result.TerminatingKey)}'.");
        }
    }

    /// <summary>Runs the voice recording and stores its result in the call record.</summary>
    private async Task RunRecordingAsync()
    {
        var recorder = new VoiceRecorder(
            _player,
            this,
            this,
            TimeProvider.System,
            _log,
            _record.CallId,
            _settings.RecordingsFolder,
            _settings.MinFreeDiskMegabytes,
            _keyInput);

        var options = new VoiceRecordingOptions
        {
            InstructionPromptFile = _settings.RecordPrompt,
            RetryPromptFile = _settings.RecordRetryPrompt,
            StartBeep = _settings.RecordStartBeep,
            MaxSeconds = _settings.RecordMaxSeconds,
            MinSeconds = _settings.RecordMinSeconds,
            SilenceTimeoutSeconds = _settings.RecordSilenceTimeoutSeconds,
            InitialSilenceTimeoutSeconds = _settings.RecordInitialSilenceTimeoutSeconds,
            SilenceThresholdDb = _settings.RecordSilenceThresholdDb,
            EndKey = _settings.RecordEndKey,
            Retries = _settings.RecordRetries,
            RecordingsFolder = _settings.RecordingsFolder,
            MinFreeDiskMegabytes = _settings.MinFreeDiskMegabytes,
        };

        _recordingActive = true;
        // Flush any audio that arrived before recording started (including during the instruction prompt).
        try
        {
            this.DrainPending();
        }
        catch
        {
        }

        _log.Info(
            $"[{_record.CallId}] recording voice. " +
            $"maxSeconds={options.MaxSeconds}, minSeconds={options.MinSeconds}, silenceTimeout={options.SilenceTimeoutSeconds}s, " +
            $"initialSilence={options.InitialSilenceTimeoutSeconds}s, threshold={options.SilenceThresholdDb}dBFS, " +
            $"endKey={(string.IsNullOrEmpty(options.EndKey) ? "none" : options.EndKey)}, retries={options.Retries}.");

        var result = await recorder.RecordAsync(options, _cts.Token);

        _record.RecordOutcome = result.Outcome.ToString();
        _record.RecordAttemptsUsed = result.AttemptsUsed;
        _record.RecordAttemptDetails = result.Attempts;
        _record.RecordTotalElapsedSeconds = result.TotalElapsed.TotalSeconds;

        _log.Info(
            $"[{_record.CallId}] recording finished: outcome {result.Outcome}, attempts {result.AttemptsUsed}, " +
            $"total {result.TotalElapsed.TotalSeconds:F2}s" + (result.FailureReason != null ? $", reason {result.FailureReason}" : "") + ".");

        _recordingActive = false;
    }

    /// <summary>True when the call is over: the caller hung up, we hung up, or the call was stopped.</summary>
    private bool IsCallEnded
    {
        get
        {
            if (_cts.IsCancellationRequested)
            {
                return true;
            }

            lock (_sync)
            {
                return _ended;
            }
        }
    }

    /// <summary>
    /// Ends a Record or Collect call after the goodbye prompt: wait the configured delay, then send
    /// BYE. A call that already ended gets nothing, and a held call waits for the resume.
    /// </summary>
    private async Task EndAfterGoodbyeAsync()
    {
        var action = GoodbyeHangUp.Decide(_settings.MediaMode, _settings.HangUpAfterGoodbye, IsHeld, IsCallEnded);
        if (action == GoodbyeHangUpAction.WaitForResume)
        {
            _log.Info($"[{_record.CallId}] the caller is on hold. The call ends when it resumes or the caller hangs up.");
            while (!IsCallEnded && IsHeld)
            {
                try
                {
                    await Task.Delay(50, _cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            action = GoodbyeHangUp.Decide(_settings.MediaMode, _settings.HangUpAfterGoodbye, IsHeld, IsCallEnded);
        }

        if (action != GoodbyeHangUpAction.HangUpNow)
        {
            return;
        }

        if (_settings.HangUpDelayMilliseconds > 0)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(_settings.HangUpDelayMilliseconds), _cts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        // The caller may have hung up during the delay: then there is nothing to end.
        if (IsCallEnded)
        {
            return;
        }

        await HangUpAsync("the IVR flow finished", waitForMediaLoop: false);
    }

    /// <summary>
    /// Plays the goodbye prompt once. A missing or broken file never ends the call. When the call
    /// already ended, the prompt does not start, so no start or end line is written.
    /// </summary>
    private async Task PlayGoodbyePromptAsync()
    {
        if (IsCallEnded)
        {
            _record.GoodbyePromptOutcome = "CallEnded";
            return;
        }

        var file = _settings.GoodbyePrompt;
        _record.GoodbyePromptFile = file;

        PromptAudio audio;
        try
        {
            audio = _prompts.Load(file);
        }
        catch (PromptAudioException ex)
        {
            _log.Warn($"[{_record.CallId}] goodbye prompt '{file}' cannot be played: {ex.Message} The call continues with silence.");
            return;
        }
        catch (Exception ex)
        {
            _log.Warn($"[{_record.CallId}] goodbye prompt '{file}' cannot be played: {ex.GetType().Name}: {ex.Message} The call continues with silence.");
            return;
        }

        _log.Info($"[{_record.CallId}] goodbye prompt start: '{file}'.");
        var result = await _player.PlayAsync(file, interruptOnKey: false, _cts.Token).ConfigureAwait(false);
        _record.GoodbyePromptOutcome = result.Outcome.ToString();
        _log.Info($"[{_record.CallId}] goodbye prompt end: '{file}', outcome {result.Outcome}, frames sent {result.FramesSent}.");
    }

    /// <summary>The G.711 payload type of this call: 0 for PCMU, 8 for PCMA.</summary>
    public byte PayloadType => _payloadType;

    /// <inheritdoc/>
    public PromptLibrary Prompts => _prompts;

    /// <inheritdoc/>
    public IPromptPlayer Player => _player;

    /// <inheritdoc/>
    public IAudioInput Audio => this;

    /// <inheritdoc/>
    public IKeyInput Keys => _keyInput;

    /// <inheritdoc/>
    public IPromptMediaSink Sink => this;

    /// <inheritdoc/>
    public void SetRecordingActive(bool active) => _recordingActive = active;

    /// <summary>The call context handed to an optional call handler.</summary>
    private sealed class CallContext : ICallContext
    {
        private readonly CallSession _session;

        public CallContext(CallSession session) => _session = session;

        public string CallId => _session._record.CallId;

        public string? CallerId => _session._record.Caller;

        public string? CalledNumber => _session._record.Called;

        public ICallMedia Media => _session;

        public SipLog Log => _session._log;
    }

    /// <inheritdoc/>
    public bool IsHeld
    {
        get { lock (_sync) { return _held; } }
    }

    /// <inheritdoc/>
        public Task<AudioPacket?> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        return _audioQueue.ReadAsync(timeout, cancellationToken);
    }

    public int DrainPending()
    {
        return _audioQueue.DrainPending();
    }

    /// <summary>Sends one prompt frame. The player encodes nothing; the codec of the call decides the bytes.</summary>
    public void SendPromptFrame(short[] samples, int offset, int count, bool marker)
    {
        var payload = new byte[count];
        for (var i = 0; i < count; i++)
        {
            payload[i] = _payloadType == 8
                ? ToneAudio.LinearToALaw(samples[offset + i])
                : ToneAudio.LinearToMuLaw(samples[offset + i]);
        }

        SendPayload(payload, marker);
    }

    private void SendAudio(short[] samples)
    {
        var payload = new byte[samples.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            payload[i] = _payloadType == 8
                ? ToneAudio.LinearToALaw(samples[i])
                : ToneAudio.LinearToMuLaw(samples[i]);
        }

        SendPayload(payload);
    }

    /// <summary>A G.711 frame of digital silence. RTP keeps flowing, so the phone does not time out.</summary>
    public static bool SendsSilenceAfterGoodbye(string mediaMode)
    {
        return !string.Equals(mediaMode, "TestTone", StringComparison.OrdinalIgnoreCase);
    }

    private void SendSilence()
    {
        var payload = new byte[SamplesPerFrame];
        Array.Fill(payload, _payloadType == 8 ? ToneAudio.ALawSilence : ToneAudio.MuLawSilence);
        SendPayload(payload);
    }

    private void SendPayload(byte[] payload, bool marker = false)
    {
        _rtp?.Send(BuildRtpPacket(_payloadType, payload, marker));
        Interlocked.Increment(ref _packetsSent);
        _timestamp += (uint)payload.Length;
    }

    private byte[] BuildRtpPacket(byte payloadType, byte[] payload, bool marker = false)
    {
        var packet = new byte[12 + payload.Length];
        packet[0] = 0x80;
        packet[1] = (byte)((payloadType & 0x7F) | (marker ? 0x80 : 0x00));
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
            _log.Info($"[{_record.CallId}] first RTP packet received, {packet.Length} bytes, payload type {packet[1] & 0x7F}.");
        }

        var payloadType = packet[1] & 0x7F;

        // Hand only audio packets to the recorder. The negotiated codec is payload type 0 (PCMU) or 8 (PCMA);
        // telephone-event packets and anything else are never audio.
        if (payloadType == _payloadType && (_payloadType == 0 || _payloadType == 8) && packet.Length >= 12)
        {
            var audioPayload = new byte[packet.Length - 12];
            Buffer.BlockCopy(packet, 12, audioPayload, 0, audioPayload.Length);
            var audioTimestamp = ((uint)packet[4] << 24) | ((uint)packet[5] << 16) | ((uint)packet[6] << 8) | packet[7];
            var audioSequence = (ushort)((packet[2] << 8) | packet[3]);
            var audioPacket = new AudioPacket(audioPayload, audioTimestamp, audioSequence, DateTimeOffset.UtcNow, payloadType);
            if (_recordingActive)
            {
                if (!_audioChannel.Writer.TryWrite(audioPacket))
                {
                    Interlocked.Increment(ref _audioPacketsDropped);
                }
            }
        }

        // Only the payload type that CUCM offered for telephone-event can carry a key. Audio is never a key.
        if (_telephoneEventPayloadType == 255 || payloadType != _telephoneEventPayloadType || packet.Length < 16)
        {
            return;
        }

        // RFC 4733: one press is several packets with the same RTP timestamp, then the end bit,
        // which a phone may repeat. All packets of one press carry the same timestamp, so a new
        // timestamp means a new press. This gives exactly one digit per press.
        var payload = packet.AsSpan(12);
        var keyEvent = payload[0];
        var timestamp = ((uint)packet[4] << 24) | ((uint)packet[5] << 16) | ((uint)packet[6] << 8) | packet[7];

        lock (_dtmfSync)
        {
            if (keyEvent == _lastKeyEvent && timestamp == _lastKeyTimestamp)
            {
                return;
            }

            _lastKeyEvent = keyEvent;
            _lastKeyTimestamp = timestamp;
        }

        _record.KeyEventsReceived++;

        var digit = keyEvent switch
        {
            >= 0 and <= 9 => (char)('0' + keyEvent),
            10 => '*',
            11 => '#',
            _ => '\0',
        };

        if (digit == '\0')
        {
            _log.Info(
                $"[{_record.CallId}] received a telephone-event {keyEvent}, which is not a digit. " +
                $"Total key events so far: {_record.KeyEventsReceived}.");
            return;
        }

        _record.AddKeyDigit(digit);
        _player.OfferKey(digit);
        _keyInput.Push(digit);
        _log.Info(_settings.LogKeyValues
            ? $"[{_record.CallId}] received key '{digit}'. Total key events so far: {_record.KeyEventsReceived}. Digits so far: {_record.KeyDigits}."
            : $"[{_record.CallId}] received a key event. Total key events so far: {_record.KeyEventsReceived}.");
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
        _log.Info($"[{_record.CallId}] <- ACK");

        if (_weSentOffer && !string.IsNullOrWhiteSpace(ack.Body))
        {
            var answer = SdpHelper.Parse(ack.Body);
            if (answer != null && answer.MediaPort > 0)
            {
                var address = IPAddress.TryParse(answer.ConnectionAddress, out var parsed) ? parsed : _remoteSip.Address;
                SetRemote(new IPEndPoint(address, answer.MediaPort));
            }

            if (answer != null && answer.TelephoneEventPayloadType >= 0)
            {
                _telephoneEventPayloadType = (byte)answer.TelephoneEventPayloadType;
                _record.TelephoneEventOffered = true;
                _record.TelephoneEventPayloadType = answer.TelephoneEventPayloadType;
            }

            if (answer != null && !answer.HasPcmu && answer.HasPcma)
            {
                _sendPcmu = false;
                _sendPcma = true;
                _payloadType = 8;
                _record.Codec = "PCMA";
            }

            _log.Info(
                $"[{_record.CallId}] the ACK carried the SDP answer. Codec {_record.Codec}, " +
                $"telephone-event {(_telephoneEventPayloadType == 255 ? "not offered" : $"pt {_telephoneEventPayloadType}")}.");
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
                _log.Info($"[{_record.CallId}] <- re-INVITE: hold (inactive). Audio paused.");
            }
            else if (offer.SendOnly)
            {
                _held = true;
                _record.AddReInvite("hold (sendonly)");
                _log.Info($"[{_record.CallId}] <- re-INVITE: hold (sendonly). Audio paused.");
            }
            else
            {
                if (_held)
                {
                    _record.AddReInvite("resume (sendrecv)");
                    _log.Info($"[{_record.CallId}] <- re-INVITE: resume. Audio continues.");
                }
                else
                {
                    _record.AddReInvite("session refresh (sendrecv)");
                    _log.Info($"[{_record.CallId}] <- re-INVITE: session refresh. Audio continues.");
                }

                _held = false;
            }

            // A hold pauses the prompt and keeps its position. Resume plays on from there.
            _player.IsPaused = _held;

            if (offer.MediaPort > 0 && IPAddress.TryParse(offer.ConnectionAddress, out var address))
            {
                SetRemote(new IPEndPoint(address, offer.MediaPort));
                _log.Info(
                    $"[{_record.CallId}] the re-INVITE changed the media address to {_record.RemoteRtpEndPoint}. " +
                    "RTP from the old address is now ignored.");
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

    public async Task OnCallerHangUpAsync() => await HangUpAsync("the caller hung up", sendBye: false);

    public async Task OnCancelAsync() => await HangUpAsync("the caller cancelled the call", sendBye: false);

    public void OnByeResponse() => _byeAnswered.TrySetResult(true);

    private async Task HangUpAsync(string reason, bool sendBye = true, bool waitForMediaLoop = true)
    {
        lock (_sync)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
        }

        _log.Info($"[{_record.CallId}] hanging up: {reason}");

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

        // Give the media loop a short window to store the collection result before the summary is logged.
        // A hang-up from inside the media loop has its result stored already.
        if (waitForMediaLoop && _mediaLoopTask != null)
        {
            try
            {
                await Task.WhenAny(_mediaLoopTask, Task.Delay(500)).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }

        Finish(reason);
    }

    private async Task SendByeAsync()
    {
        var remoteUri = _invite.Header.Contact?.FirstOrDefault()?.ContactURI
                        ?? new SIPURI(SIPSchemesEnum.sip, _remoteSip.Address, _remoteSip.Port);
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
            _log.Debug($"[{_record.CallId}] -> BYE");
            await _transport.SendRequestAsync(bye);
            var answered = await Task.WhenAny(_byeAnswered.Task, Task.Delay(500)).ConfigureAwait(false);
            if (answered == _byeAnswered.Task)
            {
                _log.Debug($"[{_record.CallId}] <- 200 OK to BYE");
                return;
            }
        }
    }

    /// <summary>Our SDP names the codecs we send and the telephone-event payload type from the offer.</summary>
    private string BuildOurSdp(string? direction = null)
    {
        var codecs = new List<string>();
        if (_sendPcmu)
        {
            codecs.Add("PCMU");
        }

        if (_sendPcma)
        {
            codecs.Add("PCMA");
        }

        var telephoneEventPayloadType = _telephoneEventPayloadType == 255
            ? DefaultTelephoneEventPayloadType
            : _telephoneEventPayloadType;

        return SdpHelper.Build(_settings.MediaIp, _rtp?.LocalPort ?? 0, codecs, telephoneEventPayloadType, direction);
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
        _log.Info($"[{_record.CallId}] -> 100 Trying");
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
        _record.CodecPayloadType = _payloadType;
        _record.RtpPacketsSent = Interlocked.Read(ref _packetsSent);
        _record.RtpPacketsReceived = Interlocked.Read(ref _packetsReceived);
        _record.RtpPacketsIgnored = Interlocked.Read(ref _packetsIgnored);
        _record.RtcpPacketsReceived = _rtcp?.Packets ?? 0;
        _record.RtpSocketResets = Interlocked.Read(ref _socketResets);
        _log.Info($"[{_record.CallId}] call ended: {reason}");
        _log.Info(_record.Summary());
        _rtcp?.Dispose();
        _rtp?.Dispose();
        _server?.OnCallFinished(this);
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

        _rtcp?.Dispose();
        _rtp?.Dispose();
        _cts.Dispose();
    }
}
