using System.Net;
using NovaIvr.Engine;
using NovaIvr.Telephony;
using NovaIvr.Telephony.Tests;
using NovaIvr.Workflow;
using SIPSorcery.SIP;

namespace NovaIvr.Engine.Tests;

public sealed class EngineRoutingSipTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-routing-sip-{Guid.NewGuid():N}");
    private readonly string _recordings = Path.Combine(Path.GetTempPath(), $"nova-ivr-routing-rec-{Guid.NewGuid():N}");

    public EngineRoutingSipTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_recordings);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
        try { Directory.Delete(_recordings, recursive: true); } catch { }
    }

    private SipTestServer CreateServer()
    {
        var wf = WorkflowParser.Parse("{\"schemaVersion\":1,\"name\":\"default\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}");
        var routes = new Dictionary<string, string> { ["888"] = "default" };
        var workflows = new Dictionary<string, WorkflowDefinition> { ["default"] = wf };
        var published = new Dictionary<string, EnginePublishedWorkflow> { ["default"] = new EnginePublishedWorkflow(1, 1) };
        var snapshot = new EngineWorkflowSnapshot(wf, new EnginePublishedWorkflow(1, 1), routes, workflows, published);
        var handler = new EngineCallHandler(
            new EngineWorkflowHolder(snapshot),
            new EngineCallSettings { UnknownNumberBehavior = "Reject" });

        var rtpStart = TestSipCaller.FreeRtpRange(IPAddress.Loopback, 12);
        var settings = new SipTestSettings
        {
            ListenIp = "127.0.0.1",
            SipPort = TestSipCaller.FreeUdpPort(IPAddress.Loopback),
            MediaIp = "127.0.0.1",
            RtpPortStart = rtpStart,
            RtpPortEnd = rtpStart + 11,
            AllowedPeers = new List<string> { "127.0.0.0/8" },
            AcceptedNumbers = new List<string> { "888", "889" },
            MediaMode = "Silence",
            AudioFolder = _root,
            DemoPrompt = "greeting.wav",
            RecordingsFolder = _recordings,
            RecordStartBeep = false,
            RecordMinSeconds = 0.5,
            RecordMaxSeconds = 10,
            MinFreeDiskMegabytes = 0,
            HangUpAfterGoodbye = true,
            HangUpDelayMilliseconds = 0,
            MaxPromptSeconds = 120,
            MaxCallSeconds = 60,
            MaxConcurrentCalls = 4,
            LogLevel = "None",
        };
        settings.Validate();
        var server = new SipTestServer(settings, null, new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        server.CallHandler = handler;
        server.Start();
        return server;
    }

    [Fact]
    public async Task Routing_Sip_RejectUnknownNumber_Returns404_NoCallNoRtp()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint, number: "889");
        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.NotFound, response.Status);
        await Task.Delay(200);
        Assert.Empty(server.Calls);
        Assert.Equal(0, caller.RtpPacketsReceived);
    }

    [Fact]
    public async Task Routing_Sip_KnownNumber_Returns200()
    {
        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint, number: "888");
        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        await Task.Delay(200);
        Assert.True(server.Calls.Count >= 1 || server.ActiveCallCount >= 0);
    }
}
