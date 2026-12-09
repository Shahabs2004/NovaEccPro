using System.Net;
using NovaIvr.SipTest;
using SIPSorcery.SIP;

namespace NovaIvr.SipTest.Tests;

/// <summary>
/// Loopback tests. A pass here only proves the program works with a SIPSorcery caller on this machine.
/// It does not prove anything about CUCM.
/// </summary>
public sealed class SipTestServerTests
{
    private const int MaxCallSeconds = 20;

    private static SipTestServer CreateServer(params string[] allowedPeers)
    {
        var sipPort = TestSipCaller.FreeUdpPort(IPAddress.Loopback);
        var rtpStart = TestSipCaller.FreeUdpPort(IPAddress.Loopback);
        var settings = new SipTestSettings
        {
            ListenIp = "127.0.0.1",
            SipPort = sipPort,
            MediaIp = "127.0.0.1",
            RtpPortStart = rtpStart,
            RtpPortEnd = rtpStart + 8,
            AllowedPeers = allowedPeers.Length == 0 ? new List<string> { "127.0.0.1" } : allowedPeers.ToList(),
            PromptWav = "",
            MaxCallSeconds = MaxCallSeconds,
        };
        settings.Validate();

        var server = new SipTestServer(settings, PromptAudio.GenerateTone(0.5), logDirectory: null);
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
    public async Task TheCallIsAnsweredAudioArrivesKeysAreLoggedOnceAndTheAppHangsUp()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 3), "The caller received no RTP audio.");

        foreach (var digit in "123#")
        {
            await caller.SendKeyAsync(digit);
            await Task.Delay(50);
        }

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after '#'.");
        Assert.True(await WaitUntilAsync(() => caller.ByeReceived), "The caller did not get a BYE.");

        var call = server.Calls[0];
        Assert.True(call.InviteHadSdp);
        Assert.Equal("PCMU", call.Codec);
        Assert.True(call.TelephoneEventOffered);
        Assert.Equal(new[] { "1", "2", "3", "#" }, call.Digits);
        Assert.Equal(1, call.Digits.Count(d => d == "1"));
        Assert.Equal(1, call.Digits.Count(d => d == "2"));
        Assert.Equal(1, call.Digits.Count(d => d == "3"));
        Assert.Equal(1, call.Digits.Count(d => d == "#"));
        Assert.Contains("pressed #", call.EndReason);
        Assert.True(call.RtpPacketsSent > 3);
    }

    [Fact]
    public async Task CallerHangUpDuringThePromptIsFollowedByASecondCall()
    {
        using var server = CreateServer();
        using var first = new TestSipCaller(server.LocalEndPoint);

        var firstResponse = await first.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, firstResponse.Status);

        await Task.Delay(200);
        await first.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The first call did not end.");
        Assert.Contains("caller hung up", server.Calls[0].EndReason);

        using var second = new TestSipCaller(server.LocalEndPoint);
        var secondResponse = await second.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, secondResponse.Status);
        Assert.True(await WaitUntilAsync(() => second.RtpPacketsReceived > 3), "The second call got no audio.");
    }

    [Fact]
    public async Task ASecondCallWhileOneIsActiveGets486()
    {
        using var server = CreateServer();
        using var first = new TestSipCaller(server.LocalEndPoint);
        using var second = new TestSipCaller(server.LocalEndPoint);

        var firstResponse = await first.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, firstResponse.Status);

        var secondResponse = await second.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.BusyHere, secondResponse.Status);
    }

    [Fact]
    public async Task APeerThatIsNotInAllowedPeersGets403()
    {
        using var server = CreateServer("127.0.0.1");
        using var caller = new TestSipCaller(server.LocalEndPoint, "127.0.0.2");

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Forbidden, response.Status);
        Assert.Empty(server.Calls);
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
    public async Task PcmaOnlyOfferIsAnsweredWithPcmaAndAudioArrivesWithPayloadType8()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync(pcmaOnly: true, telephoneEventPayloadType: 96);

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.Contains("m=audio", response.Body);
        Assert.DoesNotContain("PCMU", response.Body);
        Assert.Contains("a=rtpmap:8 PCMA/8000", response.Body);
        Assert.Contains("a=rtpmap:96 telephone-event/8000", response.Body);

        Assert.True(
            await WaitUntilAsync(() => caller.PacketsWithPayloadType(8) > 3),
            "The caller received no RTP audio with payload type 8 (PCMA).");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after the caller hung up.");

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

        Assert.True(await WaitUntilAsync(() => caller.RtpPacketsReceived > 3), "The caller received no audio after the delayed-offer answer.");

        await caller.SendKeyAsync('#');

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after '#'.");

        var call = server.Calls[0];
        Assert.False(call.InviteHadSdp);
        Assert.Equal("PCMU", call.Codec);
        Assert.Equal(new[] { "#" }, call.Digits);
    }
}
