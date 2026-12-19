using System.Net;
using SIPSorcery.SIP;

namespace NovaIvr.Telephony;

/// <summary>
/// The SIP test endpoint: one UDP transport, several calls at the same time, no registration.
/// This step answers calls and plays a tone. It never places a call.
/// </summary>
public sealed class SipTestServer : IIvrSipEndpoint
{
    private readonly SipTestSettings _settings;
    private readonly SipLog _log;
    private readonly SipLogOptions _displayOptions;
    private readonly IPAddress _bindAddress;
    private readonly PromptLibrary _prompts;
    private readonly object _sync = new();
    private readonly List<CallRecord> _calls = new();
    private readonly Dictionary<string, CallSession> _active = new(StringComparer.Ordinal);

    private SIPTransport? _transport;
    private bool _stopped;
    private bool _beginStopped;

    public SipTestServer(SipTestSettings settings, string? logDirectory, SipLogOptions? options = null)
    {
        _settings = settings;
        _displayOptions = options ?? new SipLogOptions();
        _log = new SipLog(logDirectory, settings.LogLevel, _displayOptions);
        _bindAddress = ResolveBindAddress(settings.ListenIp);
        _prompts = new PromptLibrary(settings.AudioFolder, settings.MaxPromptSeconds);
    }

    public IReadOnlyList<CallRecord> Calls
    {
        get { lock (_sync) { return _calls.ToArray(); } }
    }

    public int ActiveCallCount
    {
        get { lock (_sync) { return _active.Count; } }
    }

    public SipLog Log => _log;

    /// <summary>The audio folder with the prompts.</summary>
    public PromptLibrary Prompts => _prompts;

    public IPEndPoint LocalEndPoint => new(_bindAddress, _settings.SipPort);

    /// <summary>
    /// Optional call handler. When it is set, every answered call runs the handler instead of the
    /// media mode. The handler runs once per call, and calls run independently.
    /// </summary>
    public ICallHandler? CallHandler { get; set; }

    public event Action<CallRecord>? CallCompleted;

    public static IPAddress ResolveBindAddress(string text) => IPAddress.Parse(text);

    public void Start()
    {
        var endpoint = new IPEndPoint(_bindAddress, _settings.SipPort);
        SIPTransport transport;
        try
        {
            transport = new SIPTransport();
            transport.AddSIPChannel(new SIPUDPChannel(endpoint));
        }
        catch (Exception ex)
        {
            throw new SipTestConfigurationException(
                $"Cannot listen for SIP on {endpoint}. UDP port {_settings.SipPort} is in use by another program, or it is blocked, " +
                $"or listenIp '{_settings.ListenIp}' is not an address of this computer. " +
                $"Check the port with: netstat -ano | findstr :{_settings.SipPort}. " +
                $"Then stop the other program, or set another sipPort in appsettings.json. ({ex.Message})");
        }

        _transport = transport;
        _transport.SIPTransportRequestReceived += OnRequestAsync;
        _transport.SIPTransportResponseReceived += OnResponseAsync;

        _log.Info(
            $"Listening for SIP over UDP on {endpoint}. Media mode: " +
            (CallHandler != null
                ? "Workflow (a call handler runs the IVR flow)." :
                _settings.SilenceMedia ? "Silence (G.711 silence, no tone)." :
                _settings.PromptMedia ? $"Prompt (plays '{_settings.DemoPrompt}' once, then silence)." :
                _settings.CollectMedia ? $"Collect (collects keypad digits, then plays '{_settings.GoodbyePrompt}')." :
                _settings.RecordMedia ? $"Record (records the caller's voice, then plays '{_settings.GoodbyePrompt}')." :
                _settings.DemoMedia ? $"Demo (greeting, branch code, recording, goodbye)." : "TestTone.") +
            $" Key values in the log: {_settings.LogKeyValues}.");

        LogPromptFiles();
    }

    /// <summary>Lists the audio folder at startup: every valid prompt, and every file that cannot be used.</summary>
    private void LogPromptFiles()
    {
        var files = _prompts.Scan();
        var valid = files.Count(file => file.IsValid);
        var demoPart = _displayOptions.LogDemoPrompt ? $" Demo prompt: '{_settings.DemoPrompt}'." : "";
        _log.Info($"Audio folder: {_prompts.Folder}. {valid} of {files.Count} WAV files are valid prompts.{demoPart}");

        foreach (var file in files.Where(file => file.IsValid))
        {
            _log.Info($"  prompt '{file.Name}': {file.Duration.TotalSeconds:F1} s");
        }

        foreach (var file in files.Where(file => !file.IsValid))
        {
            _log.Warn($"  prompt '{file.Name}' cannot be used: {file.Reason}");
        }

        if (_settings.PromptMedia)
        {
            var demo = files.FirstOrDefault(file => string.Equals(file.Name, _settings.DemoPrompt, StringComparison.OrdinalIgnoreCase));
            if (demo == null)
            {
                _log.Warn(
                    $"The demo prompt '{_settings.DemoPrompt}' is not in the audio folder. Calls will play silence. " +
                    "Put the file there, or run the program with --make-sample-audio to write the placeholders.");
            }
            else if (!demo.IsValid)
            {
                _log.Warn($"The demo prompt '{_settings.DemoPrompt}' cannot be used: {demo.Reason} Calls will play silence.");
            }

            return;
        }

        if (!_settings.CollectMedia)
        {
            return;
        }

        foreach (var name in new[] { _settings.CollectPrompt, _settings.CollectRetryPrompt, _settings.GoodbyePrompt })
        {
            var file = files.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (file == null)
            {
                _log.Warn($"The prompt '{name}' is not in the audio folder. Calls will skip it.");
            }
            else if (!file.IsValid)
            {
                _log.Warn($"The prompt '{name}' cannot be used: {file.Reason} Calls will skip it.");
            }
        }
    }

    private async Task OnRequestAsync(SIPEndPoint local, SIPEndPoint remoteSipEndPoint, SIPRequest request)
    {
        var remote = remoteSipEndPoint.GetIPEndPoint();
        try
        {
            if (!_settings.IsAllowedPeer(remote.Address))
            {
                _log.Warn(
                    $"[{request.Header.CallId}] {request.Method} from {remote.Address} is rejected: the address is not in allowedPeers. Sent 403.");
                if (request.Method != SIPMethodsEnum.ACK && request.Method != SIPMethodsEnum.CANCEL)
                {
                    await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.Forbidden);
                }

                return;
            }

            switch (request.Method)
            {
                case SIPMethodsEnum.OPTIONS:
                    _log.Info($"[{request.Header.CallId}] <- OPTIONS from {remote.Address}. Sent 200 OK.");
                    await SendOptionsOkAsync(request);
                    break;

                case SIPMethodsEnum.INVITE:
                    await HandleInviteAsync(request, remote);
                    break;

                case SIPMethodsEnum.ACK:
                    FindCall(request)?.OnAck(request);
                    break;

                case SIPMethodsEnum.BYE:
                    await HandleByeAsync(request, remote);
                    break;

                case SIPMethodsEnum.CANCEL:
                    await HandleCancelAsync(request, remote);
                    break;

                default:
                    _log.Warn($"[{request.Header.CallId}] the method {request.Method} is not supported here. Sent 405.");
                    await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.MethodNotAllowed);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Error($"[{request.Header.CallId}] error while handling {request.Method} from {remote.Address}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task OnResponseAsync(SIPEndPoint local, SIPEndPoint remoteSipEndPoint, SIPResponse response)
    {
        if (response.Header.CSeqMethod == SIPMethodsEnum.BYE)
        {
            lock (_sync)
            {
                if (_active.TryGetValue(response.Header.CallId ?? "", out var session))
                {
                    session.OnByeResponse();
                }
            }
        }

        await Task.CompletedTask;
    }

    private async Task SendOptionsOkAsync(SIPRequest request)
    {
        var response = SIPResponse.GetResponse(request, SIPResponseStatusCodesEnum.Ok, null);
        response.Header.Allow = "INVITE, ACK, CANCEL, BYE, OPTIONS, NOTIFY";
        await _transport!.SendResponseAsync(response);
    }

    private async Task HandleInviteAsync(SIPRequest request, IPEndPoint remote)
    {
        var callId = request.Header.CallId ?? "";
        CallSession? existing;
        lock (_sync)
        {
            _active.TryGetValue(callId, out existing);
        }

        if (existing != null)
        {
            await existing.OnReInviteAsync(request);
            return;
        }

        bool beginStopped;
        lock (_sync)
        {
            beginStopped = _beginStopped;
        }

        if (beginStopped)
        {
            _log.Info($"[{callId}] INVITE rejected: service is stopping. Sent 503 Service Unavailable.");
            await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.ServiceUnavailable);
            return;
        }

        var called = request.Header.To?.ToURI?.User ?? "";
        if (!_settings.IsAcceptedNumber(called))
        {
            _log.Warn($"[{callId}] INVITE to '{called}' is rejected: the number is not in acceptedNumbers. Sent 404 Not Found.");
            await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.NotFound);
            return;
        }

        if (CallHandler is IRejectsCalledNumbers rejector && rejector.RejectsCalledNumber(called))
        {
            _log.Warn($"[{callId}] INVITE to '{called}' is rejected: the called number is not a configured route. Sent 404 Not Found.");
            await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.NotFound);
            return;
        }

        CallSession? session = null;
        var overLimit = false;
        lock (_sync)
        {
            if (_active.Count >= _settings.MaxConcurrentCalls)
            {
                overLimit = true;
            }
            else
            {
                session = new CallSession(_transport!, _settings, _log, _prompts, request, remote);
                _active[callId] = session;
            }
        }

        if (overLimit || session == null)
        {
            _log.Warn($"[{callId}] INVITE is rejected: {_active.Count} calls are active and the limit is {_settings.MaxConcurrentCalls}. Sent 486 Busy Here.");
            await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.BusyHere);
            return;
        }

        session.AttachServer(this);
        session.Start();
    }

    private async Task HandleByeAsync(SIPRequest request, IPEndPoint remote)
    {
        await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.Ok);

        var session = FindCall(request);
        if (session != null)
        {
            await session.OnCallerHangUpAsync();
        }
        else
        {
            _log.Debug($"[{request.Header.CallId}] BYE from {remote.Address} does not belong to an active call. Sent 200 and ignored it.");
        }
    }

    private async Task HandleCancelAsync(SIPRequest request, IPEndPoint remote)
    {
        await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.Ok);

        var session = FindCall(request);
        if (session != null)
        {
            _log.Info($"[{request.Header.CallId}] CANCEL from {remote.Address}: the caller ended the call before it was answered.");
            await session.OnCancelAsync();
        }
    }

    private CallSession? FindCall(SIPRequest request)
    {
        lock (_sync)
        {
            return _active.TryGetValue(request.Header.CallId ?? "", out var session) ? session : null;
        }
    }

    private Task SendSimpleResponseAsync(SIPRequest request, SIPResponseStatusCodesEnum code)
    {
        var response = SIPResponse.GetResponse(request, code, null);
        _log.Debug($"[{request.Header.CallId}] -> {code} ({response.StatusCode}) {response.ReasonPhrase} to {request.Method}");
        return _transport!.SendResponseAsync(response);
    }

    /// <summary>Called by the call when it has ended for any reason.</summary>
    internal void OnCallFinished(CallSession session)
    {
        lock (_sync)
        {
            if (_active.TryGetValue(session.CallId, out var current) && ReferenceEquals(current, session))
            {
                _active.Remove(session.CallId);
            }

            _calls.Add(session.Record);
        }

        try
        {
            CallCompleted?.Invoke(session.Record);
        }
        catch (Exception ex)
        {
            _log.Error($"[{session.CallId}] a call-completed subscriber failed: {ex.Message}");
        }

        _log.Info($"[{session.CallId}] ready for the next call.");
    }

    public void BeginStop()
    {
        lock (_sync)
        {
            _beginStopped = true;
        }
    }

    public async Task StopAsync()
    {
        CallSession[] active;
        lock (_sync)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            active = _active.Values.ToArray();
        }

        _log.Info(_displayOptions.StopMessage);
        foreach (var session in active)
        {
            await session.OnCallerHangUpAsync();
            session.Dispose();
        }

        if (_transport != null)
        {
            _transport.Shutdown();
            _transport.Dispose();
            _transport = null;
        }
    }

    public void Dispose()
    {
        try
        {
            StopAsync().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
        }

        _log.Dispose();
    }
}
