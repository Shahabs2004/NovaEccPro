using System.Net;
using System.Net.Sockets;
using NovaIvr.SipTest;
using SIPSorcery.SIP;

namespace NovaIvr.SipTest.Tests;

/// <summary>
/// Loopback tests. A pass here only proves the program works with a SIPSorcery caller on this machine.
/// It does not prove anything about CUCM.
/// </summary>
public sealed class SipTestServerTests
{
    private static SipTestServer CreateServer(
        string[]? allowedPeers = null,
        string[]? numbers = null,
        int maxCalls = 4,
        int maxCallSeconds = 20,
        int? sipPort = null,
        string? logDirectory = null,
        bool logKeyValues = false,
        string mediaMode = "Silence",
        string logLevel = "None",
        int? rtpPortStart = null,
        int? rtpPortEnd = null)
    {
        var rangeLength = (maxCalls * 2) + 4;
        var rtpStart = rtpPortStart ?? TestSipCaller.FreeRtpRange(IPAddress.Loopback, rangeLength);
        var settings = new SipTestSettings
        {
            ListenIp = "127.0.0.1",
            SipPort = sipPort ?? TestSipCaller.FreeUdpPort(IPAddress.Loopback),
            MediaIp = "127.0.0.1",
            RtpPortStart = rtpStart,
            RtpPortEnd = rtpPortEnd ?? rtpStart + rangeLength - 1,
            AllowedPeers = allowedPeers?.ToList() ?? new List<string> { "127.0.0.0/8" },
            AcceptedNumbers = numbers?.ToList() ?? new List<string> { "888" },
            MediaMode = mediaMode,
            LogKeyValues = logKeyValues,
            ToneOnMilliseconds = 200,
            ToneOffMilliseconds = 100,
            MaxCallSeconds = maxCallSeconds,
            MaxConcurrentCalls = maxCalls,
            LogLevel = logLevel,
        };
        settings.Validate();

        var server = new SipTestServer(settings, logDirectory);
        server.Start();
        return server;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50);
        }

        return condition();
    }

    [Fact]
    public async Task OptionsFromAnAllowedPeerGets200()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.OptionsAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
    }

    [Fact]
    public async Task InviteIsAnsweredWithValidSdpAudioArrivesAndTheCallEndsOnBye()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.Contains("m=audio", response.Body);
        Assert.Contains("a=rtpmap:0 PCMU/8000", response.Body);
        Assert.Contains("a=rtpmap:8 PCMA/8000", response.Body);
        Assert.Contains("a=rtpmap:101 telephone-event/8000", response.Body);

        Assert.True(await WaitUntilAsync(() => caller.PacketsWithPayloadType(0) > 10), "The caller received no G.711 audio.");
        Assert.Equal(0, caller.PacketsWithPayloadType(8));

        await caller.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.True(call.InviteHadSdp);
        Assert.Equal("PCMU", call.Codec);
        Assert.True(call.TelephoneEventOffered);
        Assert.Equal(101, call.TelephoneEventPayloadType);
        Assert.Equal(caller.CallId, call.CallId);
        Assert.Equal("888", call.Called);
        Assert.Contains("caller hung up", call.EndReason);
        Assert.True(call.RtpPacketsSent > 10);
        Assert.True(call.RtpPacketsReceived >= 0);
        Assert.Equal(0, server.ActiveCallCount);
    }

    [Fact]
    public async Task PcmaOnlyOfferIsAnsweredWithPcmaAndAudioArrivesWithPayloadType8()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync(codecs: new[] { "PCMA" }, telephoneEventPayloadType: 96);

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.Contains("a=rtpmap:8 PCMA/8000", response.Body);
        Assert.DoesNotContain("PCMU", response.Body);
        Assert.Contains("a=rtpmap:96 telephone-event/8000", response.Body);

        Assert.True(
            await WaitUntilAsync(() => caller.PacketsWithPayloadType(8) > 10),
            "The caller received no G.711 A-law audio.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        Assert.Equal("PCMA", server.Calls[0].Codec);
        Assert.Equal(96, server.Calls[0].TelephoneEventPayloadType);
    }

    [Fact]
    public async Task InviteWithoutSdpIsAnsweredWithAnOfferAndTheCallCompletes()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync(withOffer: false);

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.False(string.IsNullOrWhiteSpace(response.Body));
        Assert.Contains("m=audio", response.Body);
        Assert.Contains("a=rtpmap:0 PCMU/8000", response.Body);
        Assert.Contains("a=rtpmap:8 PCMA/8000", response.Body);

        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 10), "The caller received no audio after the delayed-offer answer.");

        await caller.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.False(call.InviteHadSdp);
        Assert.Equal("PCMU", call.Codec);
    }

    [Fact]
    public async Task CancelAfterTheInviteEndsTheCallCleanly()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        await caller.InviteAndCancelAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The cancelled call did not end.");
        Assert.Contains("cancelled", server.Calls[0].EndReason);
        Assert.Equal(0, server.ActiveCallCount);
    }

    [Fact]
    public async Task APeerThatIsNotInAllowedPeersGets403()
    {
        using var server = CreateServer(allowedPeers: new[] { "127.0.0.1" });
        using var caller = new TestSipCaller(server.LocalEndPoint, localAddress: "127.0.0.2");

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Forbidden, response.Status);
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task ASubnetInAllowedPeersLetsTheCallIn()
    {
        using var server = CreateServer(allowedPeers: new[] { "127.0.0.0/8" });
        using var caller = new TestSipCaller(server.LocalEndPoint, localAddress: "127.0.0.3");

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
    }

    [Fact]
    public async Task AWrongNumberGets404()
    {
        using var server = CreateServer(numbers: new[] { "888" });
        using var caller = new TestSipCaller(server.LocalEndPoint, number: "999");

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.NotFound, response.Status);
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task AnOfferWithoutG711Gets488()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync(codecs: new[] { "G722" });

        Assert.Equal(SIPResponseStatusCodesEnum.NotAcceptableHere, response.Status);
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The rejected INVITE did not end.");
        Assert.Contains("no G.711", server.Calls[0].EndReason);
    }

    [Fact]
    public async Task ACallAboveTheConcurrentLimitGets486()
    {
        using var server = CreateServer(maxCalls: 1);
        using var first = new TestSipCaller(server.LocalEndPoint);
        using var second = new TestSipCaller(server.LocalEndPoint);

        var firstResponse = await first.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, firstResponse.Status);

        var secondResponse = await second.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.BusyHere, secondResponse.Status);
        Assert.Equal(1, server.ActiveCallCount);

        await first.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The first call did not end.");

        using var third = new TestSipCaller(server.LocalEndPoint);
        var thirdResponse = await third.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, thirdResponse.Status);
    }

    [Fact]
    public async Task TwoSimultaneousCallsStayIsolated()
    {
        using var server = CreateServer(maxCalls: 2);
        using var first = new TestSipCaller(server.LocalEndPoint);
        using var second = new TestSipCaller(server.LocalEndPoint);

        var firstResponse = await first.InviteAsync();
        var secondResponse = await second.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, firstResponse.Status);
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, secondResponse.Status);
        Assert.Equal(2, server.ActiveCallCount);

        Assert.True(await WaitUntilAsync(() => first.RtpPacketsReceived > 10), "Call 1 got no audio.");
        Assert.True(await WaitUntilAsync(() => second.RtpPacketsReceived > 10), "Call 2 got no audio.");

        await first.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "Call 1 did not end.");

        var before = second.RtpPacketsReceived;
        Assert.True(await WaitUntilAsync(() => second.RtpPacketsReceived > before + 5), "Call 2 stopped when call 1 ended.");
        Assert.Equal(1, server.ActiveCallCount);

        await second.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 2), "Call 2 did not end.");

        Assert.NotEqual(server.Calls[0].CallId, server.Calls[1].CallId);
        Assert.Equal(2, server.Calls.Select(c => c.CallId).Distinct().Count());
    }

    [Fact]
    public async Task AHoldReInviteIsAnsweredAndTheResumeReInviteKeepsTheAudioGoing()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 10), "The caller received no audio.");

        var hold = await caller.ReInviteAsync("a=sendonly");
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, hold.Status);
        Assert.Contains("a=sendonly", hold.Body);

        var resume = await caller.ReInviteAsync("a=sendrecv");
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, resume.Status);
        Assert.Contains("a=sendrecv", resume.Body);

        var before = caller.RtpPacketsReceived;
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > before + 5), "The audio did not come back after the resume.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var reInvites = server.Calls[0].ReInvites;
        Assert.Contains(reInvites, r => r.Contains("hold"));
        Assert.Contains(reInvites, r => r.Contains("resume"));
    }

    [Fact]
    public async Task TwoSimultaneousCallsUseDifferentEvenRtpPortsAndTheNextOddRtcpPort()
    {
        using var server = CreateServer(maxCalls: 2);
        using var first = new TestSipCaller(server.LocalEndPoint);
        using var second = new TestSipCaller(server.LocalEndPoint);

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, (await first.InviteAsync()).Status);
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, (await second.InviteAsync()).Status);

        var firstPort = first.ServerMediaEndPoint!.Port;
        var secondPort = second.ServerMediaEndPoint!.Port;

        Assert.True(firstPort % 2 == 0, $"The first RTP port {firstPort} is not even.");
        Assert.True(secondPort % 2 == 0, $"The second RTP port {secondPort} is not even.");
        Assert.NotEqual(firstPort, secondPort);

        // The next odd port holds the RTCP socket: nothing else can bind it.
        Assert.True(
            TestSipCaller.IsUdpPortBound(IPAddress.Loopback, firstPort + 1),
            $"No RTCP socket is bound on {firstPort + 1} (RTP port {firstPort} plus one).");
        Assert.True(
            TestSipCaller.IsUdpPortBound(IPAddress.Loopback, secondPort + 1),
            $"No RTCP socket is bound on {secondPort + 1} (RTP port {secondPort} plus one).");

        await first.HangUpAsync();
        await second.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 2), "A call did not end after BYE.");
    }

    [Fact]
    public async Task WhenTheRtcpPortOfAPairIsTakenTheNextPairIsUsed()
    {
        var start = TestSipCaller.FreeRtpRange(IPAddress.Loopback, 4);
        using var rtcpHolder = new UdpClient(new IPEndPoint(IPAddress.Loopback, start + 1));

        using var server = CreateServer(maxCalls: 1, rtpPortStart: start, rtpPortEnd: start + 3);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.Equal(start + 2, caller.ServerMediaEndPoint!.Port);
        Assert.True(
            TestSipCaller.IsUdpPortBound(IPAddress.Loopback, start + 3),
            $"No RTCP socket is bound on {start + 3} (the second pair of the range).");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");
    }

    [Fact]
    public async Task RtcpPacketsAreCountedAndDoNotDisturbRtpOrDtmf()
    {
        using var server = CreateServer(logKeyValues: true);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 5), "The caller received no audio.");

        var rtpPort = caller.ServerMediaEndPoint!.Port;
        await caller.SendRtcpToAsync(rtpPort + 1, count: 5);
        await Task.Delay(300);

        // RTP and the keys must keep working after the RTCP packets.
        await caller.SendAudioAsync();
        await caller.SendKeyAsync('4');
        await Task.Delay(300);

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal(5, call.RtcpPacketsReceived);
        Assert.True(call.RtpPacketsReceived > 0);
        Assert.Equal(0, call.RtpPacketsIgnored);
        Assert.Equal("4", call.KeyDigits);
        Assert.Contains("RTCP received=5", call.Summary());
    }

    [Fact]
    public async Task ASendToAClosedPhonePortDoesNotStopTheRtpReceiveLoop()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 5), "The caller received no audio.");

        // Close the phone-side RTP socket. The program keeps sending silence there, so Windows
        // answers with ICMP port unreachable. That must not end the receive loop.
        caller.CloseRtpSocket();
        await Task.Delay(600);

        // The phone comes back on another port. Its audio must still be received.
        var (newSocket, newPort) = TestSipCaller.OpenRtpOn("127.0.0.1");
        using (newSocket)
        {
            var reInvite = await caller.ReInviteWithMediaAddressAsync("127.0.0.1", newPort);
            Assert.Equal(SIPResponseStatusCodesEnum.Ok, reInvite.Status);

            await caller.SendAudioFromAsync(newSocket, count: 5);
            await Task.Delay(400);
        }

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.True(call.RtpPacketsReceived >= 5, $"Only {call.RtpPacketsReceived} RTP packets arrived after the closed port.");
        Assert.Contains("RTP socket resets=", call.Summary());
    }

    [Fact]
    public async Task WithEveryEvenPortTakenTheNextCallIsRejectedCleanly()
    {
        var start = TestSipCaller.FreeRtpRange(IPAddress.Loopback, 4);
        using var firstHolder = new UdpClient(new IPEndPoint(IPAddress.Loopback, start));
        using var secondHolder = new UdpClient(new IPEndPoint(IPAddress.Loopback, start + 2));

        using var server = CreateServer(maxCalls: 1, rtpPortStart: start, rtpPortEnd: start + 3);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.InternalServerError, response.Status);
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The rejected call did not end.");
        Assert.Contains("no free UDP port pair", server.Calls[0].EndReason);
        Assert.Equal(0, server.ActiveCallCount);
    }

    [Fact]
    public async Task RtpFromTheAddressInTheSdpIsAcceptedWhenTheSipComesFromAnotherAddress()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint, localAddress: "127.0.0.1", rtpAddress: "127.0.0.2");

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 10), "The caller received no audio.");

        // SIP comes from 127.0.0.1. The audio and the audio address in the SDP are 127.0.0.2.
        for (var i = 0; i < 10; i++)
        {
            await caller.SendAudioAsync();
            await Task.Delay(20);
        }

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        Assert.True(
            server.Calls[0].RtpPacketsReceived > 0,
            "The program dropped the RTP that came from the address in the SDP.");
    }

    [Fact]
    public async Task EveryDigitFromZeroToNineStarAndHashDecodesToTheRightCharacter()
    {
        using var server = CreateServer(logKeyValues: true);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 5), "The caller received no audio.");

        foreach (var digit in "0123456789*#")
        {
            await caller.SendKeyAsync(digit);
            await Task.Delay(30);
        }

        await Task.Delay(300);
        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal("0123456789*#", call.KeyDigits);
        Assert.Equal(12, call.KeyEventsReceived);
        Assert.Contains("digits=0123456789*#", call.Summary());
    }

    [Fact]
    public async Task OnePressWithThreeEndPacketsGivesExactlyOneDigit()
    {
        using var server = CreateServer(logKeyValues: true);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        await caller.InviteAsync();
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 5), "The caller received no audio.");

        // Three packets without the end bit, then the end bit repeated three times. One press.
        await caller.SendKeyAsync('5', endRepeats: 3);
        await Task.Delay(300);
        await caller.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal(1, call.KeyEventsReceived);
        Assert.Equal("5", call.KeyDigits);
    }

    [Fact]
    public async Task TwoPressesOfTheSameDigitGiveTwoDigits()
    {
        using var server = CreateServer(logKeyValues: true);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        await caller.InviteAsync();
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 5), "The caller received no audio.");

        await caller.SendKeyAsync('7');
        await Task.Delay(60);
        await caller.SendKeyAsync('7');
        await Task.Delay(300);
        await caller.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal(2, call.KeyEventsReceived);
        Assert.Equal("77", call.KeyDigits);
    }

    [Fact]
    public async Task AudioPacketsAreNeverCountedAsDigits()
    {
        using var server = CreateServer(logKeyValues: true);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        await caller.InviteAsync();
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 5), "The caller received no audio.");

        await caller.SendAudioFromAsync(
            new UdpClient(new IPEndPoint(caller.RtpAddress, 0)), count: 5);
        await caller.SendAudioAsync();

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.True(call.RtpPacketsReceived >= 5, $"Only {call.RtpPacketsReceived} RTP packets were received.");
        Assert.Equal(0, call.KeyEventsReceived);
        Assert.Equal("", call.KeyDigits);
    }

    [Fact]
    public async Task RtpFromAnAddressThatWasNotNegotiatedIsIgnoredCountedAndLoggedOnce()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"novasip-ignored-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            using var server = CreateServer(logDirectory: directory, logLevel: "Information");
            using var caller = new TestSipCaller(server.LocalEndPoint, rtpAddress: "127.0.0.2");

            await caller.InviteAsync();
            Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 5), "The caller received no audio.");

            // A third address, never named in the SDP, sends 5 audio packets.
            using var rogue = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.9"), 0));
            var payload = new byte[160];
            for (var i = 0; i < 5; i++)
            {
                var packet = new byte[12 + payload.Length];
                packet[0] = 0x80;
                packet[1] = 0;
                packet[2] = 0;
                packet[3] = (byte)i;
                packet[8] = 0x55;
                await rogue.SendAsync(packet, packet.Length, caller.ServerMediaEndPoint!);
                await Task.Delay(20);
            }

            await Task.Delay(300);
            await caller.HangUpAsync();
            Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

            var call = server.Calls[0];
            Assert.Equal(5, call.RtpPacketsIgnored);
            Assert.Equal(0, call.RtpPacketsReceived);
            Assert.Contains("RTP ignored=5", call.Summary());

            using var reader = new StreamReader(new FileStream(
                Path.Combine(directory, $"nova-ivr-siptest-{DateTime.Today:yyyyMMdd}.log"),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            var logText = reader.ReadToEnd();
            var warnings = logText.Split('\n').Count(line => line.Contains("ignored an RTP packet from 127.0.0.9"));
            Assert.Equal(1, warnings);
            Assert.Contains("the negotiated media address is 127.0.0.2", logText);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AReInviteThatChangesTheMediaAddressAcceptsTheNewAddressAndIgnoresTheOld()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint, rtpAddress: "127.0.0.2");

        await caller.InviteAsync();
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 5), "The caller received no audio.");

        var (newSocket, newPort) = TestSipCaller.OpenRtpOn("127.0.0.3");
        using (newSocket)
        {
            var reInvite = await caller.ReInviteWithMediaAddressAsync("127.0.0.3", newPort);
            Assert.Equal(SIPResponseStatusCodesEnum.Ok, reInvite.Status);

            // Five packets from the old address, then five from the new address in the re-INVITE.
            await caller.SendAudioFromAsync(caller.RtpSocket, count: 5);
            await caller.SendAudioFromAsync(newSocket, count: 5);
            await Task.Delay(300);
        }

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal(5, call.RtpPacketsReceived);
        Assert.Equal(5, call.RtpPacketsIgnored);
        Assert.StartsWith("127.0.0.3:", call.RemoteRtpEndPoint);
    }

    [Fact]
    public async Task SilenceModeSendsG711SilenceWithTheRightByteAndNoTone()
    {
        using var server = CreateServer(mediaMode: "Silence");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        Assert.True(
            await WaitUntilAsync(() => caller.PacketsWithPayloadType(0) > 10),
            "The caller received no G.711 packets in Silence mode.");
        Assert.True(
            caller.PacketsWithFirstPayloadByte(0xFF) > 10,
            "The G.711 mu-law silence byte 0xFF was not in the packets.");
        Assert.Equal(1, caller.DistinctFirstPayloadBytes);

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal("Silence", call.MediaMode);
        Assert.True(call.RtpPacketsSent > 10);
        Assert.Contains("media mode=Silence", call.Summary());
    }

    [Fact]
    public async Task TestToneModeStillSendsTheTone()
    {
        using var server = CreateServer(mediaMode: "TestTone");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        Assert.True(
            await WaitUntilAsync(() => caller.PacketsWithPayloadType(0) > 10),
            "The caller received no G.711 packets in TestTone mode.");
        // A 440 Hz tone sampled every 20 ms repeats its phase every 5 frames, so a tone gives at
        // least 4 different first bytes. Silence gives exactly one: 0xFF.
        Assert.True(
            caller.DistinctFirstPayloadBytes >= 4,
            $"The packets look like silence, not a tone: {caller.DistinctFirstPayloadBytes} different first bytes in " +
            $"{caller.PacketsWithPayloadType(0)} packets, {caller.PacketsWithFirstPayloadByte(0xFF)} of them 0xFF.");
        Assert.True(
            caller.PacketsWithFirstPayloadByte(0xFF) < caller.PacketsWithPayloadType(0),
            "Every packet was 0xFF, so no tone was sent.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        Assert.Equal("TestTone", server.Calls[0].MediaMode);
    }

    [Fact]
    public async Task AKeyEventIsCountedOnceAndTheValueIsNotRecorded()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 5), "The caller received no audio.");

        await caller.SendKeyAsync('5');
        await Task.Delay(300);

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end.");

        // Four RTP packets of one RFC 4733 event count as one key event.
        Assert.Equal(1, server.Calls[0].KeyEventsReceived);

        // logKeyValues is false, so the summary shows the count only.
        Assert.DoesNotContain("digits=", server.Calls[0].Summary());
        Assert.Contains("key events received=1", server.Calls[0].Summary());
    }

    [Fact]
    public async Task AMalformedMessageDoesNotCrashTheProgram()
    {
        using var server = CreateServer();
        using var raw = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));

        var garbage = new byte[] { 0x00, 0xFF, 0x13, 0x37, 0x0A, 0x0D, 0x0A, 0x0D, 0x01, 0x02 };
        for (var i = 0; i < 5; i++)
        {
            await raw.SendAsync(garbage, new IPEndPoint(IPAddress.Loopback, server.LocalEndPoint.Port));
        }

        await raw.SendAsync("INVITE sip:888@127.0.0.1 SIP/2.0\r\nBroken: \r\n\r\n"u8.ToArray(), new IPEndPoint(IPAddress.Loopback, server.LocalEndPoint.Port));
        await Task.Delay(200);

        using var caller = new TestSipCaller(server.LocalEndPoint);
        var options = await caller.OptionsAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, options.Status);

        var invite = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, invite.Status);
    }

    [Fact]
    public async Task TheCallEndsAfterMaxCallSeconds()
    {
        using var server = CreateServer(maxCallSeconds: 1);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        Assert.True(await WaitUntilAsync(() => caller.ByeReceived, 8000), "The program did not hang up after maxCallSeconds.");
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end.");

        Assert.Contains("maxCallSeconds", server.Calls[0].EndReason);
    }

    [Fact]
    public async Task ACallerHangUpIsFollowedByASecondCall()
    {
        using var server = CreateServer();
        using var first = new TestSipCaller(server.LocalEndPoint);

        var firstResponse = await first.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, firstResponse.Status);

        await Task.Delay(200);
        await first.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The first call did not end.");

        using var second = new TestSipCaller(server.LocalEndPoint);
        var secondResponse = await second.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, secondResponse.Status);
        Assert.True(await WaitUntilAsync(() => second.RtpPacketsReceived > 5), "The second call got no audio.");
    }

    [Fact]
    public void APortThatIsAlreadyInUseGivesAClearError()
    {
        using var holder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var busyPort = ((IPEndPoint)holder.Client.LocalEndPoint!).Port;

        var settings = new SipTestSettings
        {
            ListenIp = "127.0.0.1",
            SipPort = busyPort,
            MediaIp = "127.0.0.1",
            RtpPortStart = 20000,
            RtpPortEnd = 20100,
            AllowedPeers = new List<string> { "127.0.0.0/8" },
            AcceptedNumbers = new List<string> { "888" },
            LogLevel = "None",
        };

        using var server = new SipTestServer(settings, logDirectory: null);
        var error = Assert.Throws<SipTestConfigurationException>(server.Start);

        Assert.Contains("Cannot listen for SIP", error.Message);
        Assert.Contains(busyPort.ToString(), error.Message);
        Assert.Contains("netstat", error.Message);
    }

    [Fact]
    public async Task TheProgramExitsWithANonZeroCodeWhenThePortIsInUse()
    {
        using var holder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var busyPort = ((IPEndPoint)holder.Client.LocalEndPoint!).Port;

        var directory = Path.Combine(Path.GetTempPath(), $"novasip-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var settingsPath = Path.Combine(directory, "appsettings.json");
        await File.WriteAllTextAsync(settingsPath,
            $$"""
            {
              "listenIp": "127.0.0.1",
              "sipPort": {{busyPort}},
              "mediaIp": "127.0.0.1",
              "rtpPortStart": 20000,
              "rtpPortEnd": 20100,
              "allowedPeers": [ "127.0.0.0/8" ],
              "acceptedNumbers": [ "888" ],
              "logLevel": "None"
            }
            """);

        var originalError = Console.Error;
        var captured = new StringWriter();
        Console.SetError(captured);
        int exitCode;
        try
        {
            exitCode = await Program.Main(new[] { settingsPath });
        }
        finally
        {
            Console.SetError(originalError);
            Directory.Delete(directory, recursive: true);
        }

        Assert.NotEqual(0, exitCode);
        Assert.Contains("Cannot listen for SIP", captured.ToString());
    }
}
