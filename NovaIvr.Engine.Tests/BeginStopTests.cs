using System.Net;
using NovaIvr.Engine;
using NovaIvr.Telephony;
using NovaIvr.Telephony.Tests;
using SIPSorcery.SIP;

namespace NovaIvr.Engine.Tests;

public sealed class BeginStopTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-beginstop-{Guid.NewGuid():N}");
    private readonly TempAudioFolder _audio = new();

    public BeginStopTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        _audio.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private sealed class LongHandler : ICallHandler
    {
        public Task HandleAsync(ICallContext call, CancellationToken cancellationToken)
            => Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private SipTestServer CreateServer()
    {
        const int rangeLength = 8;
        var rtpStart = TestSipCaller.FreeRtpRange(IPAddress.Loopback, rangeLength);
        var settings = new SipTestSettings
        {
            ListenIp = "127.0.0.1",
            SipPort = TestSipCaller.FreeUdpPort(IPAddress.Loopback),
            MediaIp = "127.0.0.1",
            RtpPortStart = rtpStart,
            RtpPortEnd = rtpStart + rangeLength - 1,
            AllowedPeers = new List<string> { "127.0.0.0/8" },
            AcceptedNumbers = new List<string> { "888" },
            MediaMode = "Silence",
            AudioFolder = _audio.Path,
            RecordingsFolder = Path.Combine(_root, "Recordings"),
            MinFreeDiskMegabytes = 0,
            MaxConcurrentCalls = 4,
            LogLevel = "None",
        };
        settings.Validate();
        var server = new SipTestServer(settings, null);
        server.CallHandler = new LongHandler();
        server.Start();
        return server;
    }

    [Fact]
    public async Task BeginStop_RejectsNewInviteWith503AndKeepsRunningCalls()
    {
        using var server = CreateServer();
        using var first = new TestSipCaller(server.LocalEndPoint);
        var firstResponse = await first.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, firstResponse.Status);
        Assert.Equal(1, server.ActiveCallCount);

        server.BeginStop();

        using var second = new TestSipCaller(server.LocalEndPoint);
        var secondResponse = await second.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.ServiceUnavailable, secondResponse.Status);
        Assert.Equal(1, server.ActiveCallCount);

        // OPTIONS still answered 200
        var optResponse = await second.OptionsAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, optResponse.Status);

        // running call continues
        Assert.Equal(1, server.ActiveCallCount);
    }
}