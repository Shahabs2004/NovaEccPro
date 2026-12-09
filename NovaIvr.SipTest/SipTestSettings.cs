using System.Net;
using System.Text.Json;

namespace NovaIvr.SipTest;

/// <summary>A settings problem that the operator can fix. Shown without a stack trace.</summary>
public sealed class SipTestConfigurationException : Exception
{
    public SipTestConfigurationException(string message) : base(message) { }
}

/// <summary>Settings for the SIP test program, read from a JSON file.</summary>
public sealed class SipTestSettings
{
    public string ListenIp { get; set; } = "0.0.0.0";
    public int SipPort { get; set; } = 5060;
    public string MediaIp { get; set; } = "";
    public int RtpPortStart { get; set; } = 40000;
    public int RtpPortEnd { get; set; } = 40100;
    public List<string> AllowedPeers { get; set; } = new();
    public string PromptWav { get; set; } = "";
    public int MaxCallSeconds { get; set; } = 60;

    public static SipTestSettings Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new SipTestConfigurationException($"The settings file '{path}' does not exist.");
        }

        SipTestSettings? settings;
        try
        {
            var json = File.ReadAllText(path);
            settings = JsonSerializer.Deserialize<SipTestSettings>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            throw new SipTestConfigurationException($"The settings file '{path}' is not valid JSON: {ex.Message}");
        }

        if (settings == null)
        {
            throw new SipTestConfigurationException($"The settings file '{path}' is empty.");
        }

        return settings;
    }

    public void Validate()
    {
        if (!IPAddress.TryParse(ListenIp, out _))
        {
            throw new SipTestConfigurationException($"listenIp '{ListenIp}' is not a valid IP address.");
        }

        if (!IPAddress.TryParse(MediaIp, out _))
        {
            throw new SipTestConfigurationException($"mediaIp '{MediaIp}' is not a valid IP address. It is the address the other side is told to send audio to.");
        }

        if (SipPort < 1 || SipPort > 65535)
        {
            throw new SipTestConfigurationException($"sipPort {SipPort} is not a valid UDP port (1-65535).");
        }

        if (RtpPortStart < 1024 || RtpPortEnd > 65535 || RtpPortStart > RtpPortEnd)
        {
            throw new SipTestConfigurationException($"The RTP port range {RtpPortStart}-{RtpPortEnd} is not valid. It must be inside 1024-65535 and the start must not be above the end.");
        }

        if (AllowedPeers == null || AllowedPeers.Count == 0)
        {
            throw new SipTestConfigurationException("allowedPeers is empty. No call can be accepted. Add the CUCM address (or the test address) to allowedPeers. This program refuses to start with an empty list.");
        }

        foreach (var peer in AllowedPeers)
        {
            if (!IPAddress.TryParse(peer, out _))
            {
                throw new SipTestConfigurationException($"allowedPeers entry '{peer}' is not a valid IP address. Use addresses, not host names.");
            }
        }

        if (MaxCallSeconds < 1)
        {
            throw new SipTestConfigurationException($"maxCallSeconds {MaxCallSeconds} must be 1 or more.");
        }

        if (!string.IsNullOrWhiteSpace(PromptWav) && !File.Exists(PromptWav))
        {
            throw new SipTestConfigurationException($"The prompt file '{PromptWav}' does not exist. Set promptWav to an 8 kHz, 16-bit, mono WAV file, or leave it empty to play a generated tone.");
        }
    }

    public bool IsAllowedPeer(IPAddress address)
    {
        foreach (var peer in AllowedPeers)
        {
            if (IPAddress.TryParse(peer, out var allowed) && allowed.Equals(address))
            {
                return true;
            }
        }

        return false;
    }
}
