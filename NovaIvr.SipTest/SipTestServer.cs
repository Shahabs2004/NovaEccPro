using System.Net;
using System.Net.Sockets;
using SIPSorcery.SIP;

namespace NovaIvr.SipTest;

/// <summary>The SIP test endpoint: one UDP transport, one call at a time, no registration.</summary>
public sealed class SipTestServer : IDisposable
{
    private readonly SipTestSettings _settings;
    private readonly short[] _prompt;
    private readonly SipTraceLogger _log;
    private readonly IPAddress _bindAddress;
    private readonly object _sync = new();
    private readonly List<CallRecord> _calls = new();

    private SIPTransport? _transport;
    private CallSession? _current;
    private bool _stopped;

    public SipTestServer(SipTestSettings settings, short[] prompt, string? logDirectory)
    {
        _settings = settings;
        _prompt = prompt;
        _log = new SipTraceLogger(logDirectory);
        _bindAddress = ResolveBindAddress(settings.ListenIp);
    }

    public IReadOnlyList<CallRecord> Calls
    {
        get { lock (_sync) { return _calls.ToArray(); } }
    }

    public SipTraceLogger Log => _log;

    public IPEndPoint LocalEndPoint => new(_bindAddress, _settings.SipPort);

    public event Action<CallRecord>? CallCompleted;

    public static IPAddress ResolveBindAddress(string text)
    {
        var address = IPAddress.Parse(text);
        return address.Equals(IPAddress.Any) ? IPAddress.Any : address;
    }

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
                $"Cannot listen for SIP on {endpoint}. Check two things: that UDP port {_settings.SipPort} is free, " +
                $"and that listenIp '{_settings.ListenIp}' is an address of this computer. " +
                $"If another program holds the port, stop it or set another sipPort in the settings file. ({ex.Message})");
        }

        _transport = transport;
        _transport.SIPTransportRequestReceived += OnRequestAsync;
        _transport.SIPTransportResponseReceived += OnResponseAsync;

        _log.Trace($"Listening for SIP over UDP on {endpoint}.");
        _log.Trace($"Media address in SDP: {_settings.MediaIp}. RTP ports: {_settings.RtpPortStart}-{_settings.RtpPortEnd}.");
        _log.Trace($"Allowed peers: {string.Join(", ", _settings.AllowedPeers)}. Max call length: {_settings.MaxCallSeconds} s.");
        _log.Trace("This program never places a call and never transfers. It waits for CUCM to call it.");
    }

    private async Task OnRequestAsync(SIPEndPoint local, SIPEndPoint remoteSipEndPoint, SIPRequest request)
    {
        var remote = remoteSipEndPoint.GetIPEndPoint();
        try
        {
            if (!_settings.IsAllowedPeer(remote.Address))
            {
                _log.Trace($"<- {request.Method} from {remote}: the address is not in allowedPeers. Rejected with 403.");
                if (request.Method != SIPMethodsEnum.ACK && request.Method != SIPMethodsEnum.CANCEL)
                {
                    await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.Forbidden);
                }

                return;
            }

            _log.Trace($"<- {request.Method} from {remote} (call {request.Header.CallId}), caller {request.Header.From?.FromURI?.User ?? "unknown"}");

            switch (request.Method)
            {
                case SIPMethodsEnum.OPTIONS:
                    await SendOptionsOkAsync(request);
                    break;

                case SIPMethodsEnum.INVITE:
                    await HandleInviteAsync(request, remote);
                    break;

                case SIPMethodsEnum.ACK:
                    _current?.OnAck(request);
                    break;

                case SIPMethodsEnum.BYE:
                    await HandleByeAsync(request, remote);
                    break;

                case SIPMethodsEnum.CANCEL:
                    await HandleCancelAsync(request, remote);
                    break;

                default:
                    _log.Trace($"The method {request.Method} is not supported here. Replied 405.");
                    await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.MethodNotAllowed);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Trace($"Error while handling {request.Method} from {remote}: {ex.Message}");
        }
    }

    private async Task OnResponseAsync(SIPEndPoint local, SIPEndPoint remoteSipEndPoint, SIPResponse response)
    {
        if (response.Header.CSeqMethod == SIPMethodsEnum.BYE)
        {
            _current?.OnByeResponse();
        }

        await Task.CompletedTask;
    }

    private async Task SendOptionsOkAsync(SIPRequest request)
    {
        var response = SIPResponse.GetResponse(request, SIPResponseStatusCodesEnum.Ok, null);
        response.Header.Allow = "INVITE, ACK, CANCEL, BYE, OPTIONS, NOTIFY";
        _log.Trace("-> 200 OK to OPTIONS");
        await _transport!.SendResponseAsync(response);
    }

    private async Task HandleInviteAsync(SIPRequest request, IPEndPoint remote)
    {
        CallSession? session;
        CallSession? existing;
        lock (_sync)
        {
            existing = _current != null && _current.IsSameDialog(request) ? _current : null;
            session = existing == null && _current == null
                ? new CallSession(_transport!, _settings, _log, _prompt, request, remote)
                : null;
            if (session != null)
            {
                session.AttachServer(this);
                _current = session;
            }
        }

        if (existing != null)
        {
            await existing.OnReInviteAsync(request);
            return;
        }

        if (session == null)
        {
            _log.Trace("Another call is active. This INVITE is rejected with 486 Busy Here.");
            await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.BusyHere);
            return;
        }

        session.Start();
    }

    private async Task HandleByeAsync(SIPRequest request, IPEndPoint remote)
    {
        await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.Ok);

        CallSession? session;
        lock (_sync)
        {
            session = _current != null && _current.IsSameDialog(request) ? _current : null;
        }

        if (session != null)
        {
            await session.OnCallerHangUpAsync();
        }
        else
        {
            _log.Trace($"BYE from {remote} does not belong to the active call. Answered 200 and ignored.");
        }
    }

    private async Task HandleCancelAsync(SIPRequest request, IPEndPoint remote)
    {
        await SendSimpleResponseAsync(request, SIPResponseStatusCodesEnum.Ok);

        CallSession? session;
        lock (_sync)
        {
            session = _current != null && _current.IsSameDialog(request) ? _current : null;
        }

        if (session != null)
        {
            _log.Trace($"CANCEL from {remote}: the caller hung up before the call was answered.");
            await session.OnCancelAsync();
        }
    }

    private Task SendSimpleResponseAsync(SIPRequest request, SIPResponseStatusCodesEnum code)
    {
        var response = SIPResponse.GetResponse(request, code, null);
        _log.Trace($"-> {code} ({response.StatusCode}) {response.ReasonPhrase} to {request.Method}");
        return _transport!.SendResponseAsync(response);
    }

    /// <summary>Called by the call when it has ended for any reason.</summary>
    internal void OnCallFinished(CallSession session)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_current, session))
            {
                _current = null;
            }

            _calls.Add(session.Record);
        }

        try
        {
            CallCompleted?.Invoke(session.Record);
        }
        catch (Exception ex)
        {
            _log.Trace($"A call-completed subscriber failed: {ex.Message}");
        }

        _log.Trace("Ready for the next call.");
    }

    public async Task StopAsync()
    {
        CallSession? session;
        lock (_sync)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            session = _current;
        }

        _log.Trace("Stopping the SIP test program.");
        if (session != null)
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
