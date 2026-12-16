using System.Net;
using System.Net.Sockets;
using NovaIvr.SipTest;

namespace NovaIvr.SipTest.Tests;

public sealed class HostProgramTests
{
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
