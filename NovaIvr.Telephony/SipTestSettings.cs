using System.Net;
using System.Text.Json;

namespace NovaIvr.Telephony;

/// <summary>A settings problem that the operator can fix. Shown without a stack trace.</summary>
public sealed class SipTestConfigurationException : Exception
{
    public SipTestConfigurationException(string message) : base(message) { }
}

/// <summary>
/// Settings for the SIP test program. The defaults are the values of the IVR server.
/// They are read from appsettings.json next to the program, and tests set them in code.
/// </summary>
public sealed class SipTestSettings
{
    public string ListenIp { get; set; } = "0.0.0.0";
    public int SipPort { get; set; } = 5060;
    public string Transport { get; set; } = "udp";
    public string MediaIp { get; set; } = "10.7.7.14";
    public int RtpPortStart { get; set; } = 20000;
    public int RtpPortEnd { get; set; } = 20100;
    public List<string> AllowedPeers { get; set; } = new() { "10.7.7.0/24" };
    public List<string> AcceptedNumbers { get; set; } = new() { "888" };
    public string MediaMode { get; set; } = "Silence";
    public string CollectPrompt { get; set; } = "code.wav";
    public string CollectRetryPrompt { get; set; } = "problem.wav";
    public string GoodbyePrompt { get; set; } = "goodbye.wav";
    public int CollectMinDigits { get; set; } = 1;
    public int CollectMaxDigits { get; set; } = 10;
    public string CollectEndKey { get; set; } = "#";
    public int CollectFirstDigitTimeoutSeconds { get; set; } = 10;
    public int CollectInterDigitTimeoutSeconds { get; set; } = 5;
    public int CollectRetries { get; set; } = 2;
    public string RecordPrompt { get; set; } = "problem.wav";
    public string RecordRetryPrompt { get; set; } = "problem.wav";
    public string RecordingsFolder { get; set; } = "Recordings";
    public int RecordMaxSeconds { get; set; } = 60;
    public double RecordMinSeconds { get; set; } = 1.0;
    public double RecordSilenceTimeoutSeconds { get; set; } = 3;
    public double RecordInitialSilenceTimeoutSeconds { get; set; } = 6;
    public double RecordSilenceThresholdDb { get; set; } = -45;
    public string RecordEndKey { get; set; } = "#";
    public int RecordRetries { get; set; } = 2;
    public bool RecordStartBeep { get; set; } = true;
    public int MinFreeDiskMegabytes { get; set; } = 200;
    public string AudioFolder { get; set; } = "Audio";
    public string DemoPrompt { get; set; } = "greeting.wav";
    public int MaxPromptSeconds { get; set; } = 120;
    public bool LogKeyValues { get; set; }
    public int ToneFrequency { get; set; } = 440;
    public int ToneOnMilliseconds { get; set; } = 1000;
    public int ToneOffMilliseconds { get; set; } = 1000;
    public int MaxCallSeconds { get; set; } = 60;
    public bool HangUpAfterGoodbye { get; set; } = true;
    public int HangUpDelayMilliseconds { get; set; } = 500;
    public int MaxConcurrentCalls { get; set; } = 30;
    public string LogLevel { get; set; } = "Information";

    public static SipTestSettings Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new SipTestConfigurationException(
                $"The settings file '{path}' does not exist. Put appsettings.json next to the program, or give the path of a settings file.");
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
            throw new SipTestConfigurationException($"mediaIp '{MediaIp}' is not a valid IP address. It is the address that is put in the SDP, so the other side sends audio to it.");
        }

        if (SipPort < 1 || SipPort > 65535)
        {
            throw new SipTestConfigurationException($"sipPort {SipPort} is not a valid UDP port (1-65535).");
        }

        if (!string.Equals(Transport, "udp", StringComparison.OrdinalIgnoreCase))
        {
            throw new SipTestConfigurationException($"transport '{Transport}' is not supported. This program uses UDP only.");
        }

        if (RtpPortStart < 1024 || RtpPortEnd > 65535 || RtpPortStart > RtpPortEnd)
        {
            throw new SipTestConfigurationException(
                $"The RTP port range {RtpPortStart}-{RtpPortEnd} is not valid. It must be inside 1024-65535 and the start must not be above the end.");
        }

        // Each call takes a pair: an even RTP port and the next odd port for RTCP.
        var firstEven = RtpPortStart % 2 == 0 ? RtpPortStart : RtpPortStart + 1;
        var pairs = Math.Max(0, (RtpPortEnd - firstEven + 1) / 2);
        if (pairs < MaxConcurrentCalls)
        {
            throw new SipTestConfigurationException(
                $"The RTP port range {RtpPortStart}-{RtpPortEnd} has {pairs} even/odd port pairs, but maxConcurrentCalls is {MaxConcurrentCalls}. " +
                "Each call needs one even RTP port and the next odd port for RTCP. Give at least one pair per call.");
        }

        if (AllowedPeers == null || AllowedPeers.Count == 0)
        {
            throw new SipTestConfigurationException("allowedPeers is empty. No call can be accepted. Add the CUCM address, or the subnet, to allowedPeers.");
        }

        foreach (var peer in AllowedPeers)
        {
            if (!IsValidPeerEntry(peer))
            {
                throw new SipTestConfigurationException(
                    $"allowedPeers entry '{peer}' is not a valid IP address or subnet. Use an address such as 10.7.7.10, or a subnet such as 10.7.7.0/24.");
            }
        }

        if (AcceptedNumbers == null || AcceptedNumbers.Count == 0)
        {
            throw new SipTestConfigurationException("acceptedNumbers is empty. Every call would get 404. Add at least one number, for example 888.");
        }

        foreach (var number in AcceptedNumbers)
        {
            if (string.IsNullOrWhiteSpace(number) || !number.All(char.IsAsciiDigit))
            {
                throw new SipTestConfigurationException($"acceptedNumbers entry '{number}' is not a number. Use digits only, for example 888.");
            }
        }

        if (!SilenceMedia && !PromptMedia && !CollectMedia && !RecordMedia && !DemoMedia && !string.Equals(MediaMode, "TestTone", StringComparison.OrdinalIgnoreCase))
        {
            throw new SipTestConfigurationException(
                $"mediaMode '{MediaMode}' is not valid. Use Silence (G.711 silence), TestTone (the test tone), Prompt (a WAV file), Collect (collect keypad digits), Record (record the caller's voice) or Demo (run the demo flow).");
        }

        if (string.IsNullOrWhiteSpace(AudioFolder))
        {
            throw new SipTestConfigurationException(
                "audioFolder is empty. It is the folder with the WAV prompts, for example Audio. A relative name is taken from the program folder.");
        }

        if (!PromptLibrary.IsValidFileName(DemoPrompt, out var demoReason))
        {
            throw new SipTestConfigurationException($"demoPrompt is not a valid prompt name: {demoReason}");
        }

        if (!PromptLibrary.IsValidFileName(CollectPrompt, out var collectReason))
        {
            throw new SipTestConfigurationException($"collectPrompt is not a valid prompt name: {collectReason}");
        }

        if (!PromptLibrary.IsValidFileName(CollectRetryPrompt, out var retryReason))
        {
            throw new SipTestConfigurationException($"collectRetryPrompt is not a valid prompt name: {retryReason}");
        }

        if (!PromptLibrary.IsValidFileName(GoodbyePrompt, out var goodbyeReason))
        {
            throw new SipTestConfigurationException($"goodbyePrompt is not a valid prompt name: {goodbyeReason}");
        }

        if (CollectMinDigits < 1)
        {
            throw new SipTestConfigurationException($"collectMinDigits {CollectMinDigits} must be 1 or more.");
        }

        if (CollectMaxDigits < CollectMinDigits || CollectMaxDigits > 32)
        {
            throw new SipTestConfigurationException($"collectMaxDigits {CollectMaxDigits} must be between collectMinDigits ({CollectMinDigits}) and 32.");
        }

        if (CollectEndKey is not ("" or "#" or "*"))
        {
            throw new SipTestConfigurationException($"collectEndKey '{CollectEndKey}' is not valid. Use '#', '*' or an empty string for no end key.");
        }

        if (CollectFirstDigitTimeoutSeconds <= 0)
        {
            throw new SipTestConfigurationException($"collectFirstDigitTimeoutSeconds {CollectFirstDigitTimeoutSeconds} must be above 0.");
        }

        if (CollectInterDigitTimeoutSeconds <= 0)
        {
            throw new SipTestConfigurationException($"collectInterDigitTimeoutSeconds {CollectInterDigitTimeoutSeconds} must be above 0.");
        }

        if (CollectRetries < 0 || CollectRetries > 10)
        {
            throw new SipTestConfigurationException($"collectRetries {CollectRetries} must be between 0 and 10.");
        }

        // Record settings validation.
        if (!PromptLibrary.IsValidFileName(RecordPrompt, out var recordPromptReason))
        {
            throw new SipTestConfigurationException($"recordPrompt is not a valid prompt name: {recordPromptReason}");
        }

        if (!PromptLibrary.IsValidFileName(RecordRetryPrompt, out var recordRetryReason))
        {
            throw new SipTestConfigurationException($"recordRetryPrompt is not a valid prompt name: {recordRetryReason}");
        }

        if (string.IsNullOrWhiteSpace(RecordingsFolder))
        {
            throw new SipTestConfigurationException("recordingsFolder is empty. It is the folder for the recordings, for example Recordings.");
        }

        if (RecordMaxSeconds < 1 || RecordMaxSeconds > 600)
        {
            throw new SipTestConfigurationException($"recordMaxSeconds {RecordMaxSeconds} must be between 1 and 600.");
        }

        if (RecordMinSeconds <= 0 || RecordMinSeconds >= RecordMaxSeconds)
        {
            throw new SipTestConfigurationException($"recordMinSeconds {RecordMinSeconds} must be above 0 and below recordMaxSeconds ({RecordMaxSeconds}).");
        }

        if (RecordSilenceTimeoutSeconds <= 0)
        {
            throw new SipTestConfigurationException($"recordSilenceTimeoutSeconds {RecordSilenceTimeoutSeconds} must be above 0.");
        }

        if (RecordInitialSilenceTimeoutSeconds <= 0)
        {
            throw new SipTestConfigurationException($"recordInitialSilenceTimeoutSeconds {RecordInitialSilenceTimeoutSeconds} must be above 0.");
        }

        if (RecordSilenceThresholdDb < -90 || RecordSilenceThresholdDb > -10)
        {
            throw new SipTestConfigurationException($"recordSilenceThresholdDb {RecordSilenceThresholdDb} must be between -90 and -10.");
        }

        if (RecordEndKey is not ("" or "#" or "*"))
        {
            throw new SipTestConfigurationException($"recordEndKey '{RecordEndKey}' is not valid. Use '#', '*' or an empty string for no end key.");
        }

        if (RecordRetries < 0 || RecordRetries > 10)
        {
            throw new SipTestConfigurationException($"recordRetries {RecordRetries} must be between 0 and 10.");
        }

        if (MinFreeDiskMegabytes < 0)
        {
            throw new SipTestConfigurationException($"minFreeDiskMegabytes {MinFreeDiskMegabytes} must be 0 or more.");
        }

        if (MaxPromptSeconds < 1)
        {
            throw new SipTestConfigurationException($"maxPromptSeconds {MaxPromptSeconds} must be 1 or more.");
        }

        if (ToneFrequency < 100 || ToneFrequency > 4000)
        {
            throw new SipTestConfigurationException($"toneFrequency {ToneFrequency} is not valid. Use a value between 100 and 4000 Hz.");
        }

        if (ToneOnMilliseconds < 50 || ToneOnMilliseconds > 10000)
        {
            throw new SipTestConfigurationException($"toneOnMilliseconds {ToneOnMilliseconds} is not valid. Use a value between 50 and 10000.");
        }

        if (ToneOffMilliseconds < 0 || ToneOffMilliseconds > 10000)
        {
            throw new SipTestConfigurationException($"toneOffMilliseconds {ToneOffMilliseconds} is not valid. Use a value between 0 and 10000.");
        }

        if (MaxCallSeconds < 1)
        {
            throw new SipTestConfigurationException($"maxCallSeconds {MaxCallSeconds} must be 1 or more.");
        }

        if (HangUpDelayMilliseconds < 0 || HangUpDelayMilliseconds > 5000)
        {
            throw new SipTestConfigurationException(
                $"hangUpDelayMilliseconds {HangUpDelayMilliseconds} must be between 0 and 5000.");
        }

        if (MaxConcurrentCalls < 1)
        {
            throw new SipTestConfigurationException($"maxConcurrentCalls {MaxConcurrentCalls} must be 1 or more.");
        }

        SipLog.ParseLevel(LogLevel);
    }

    /// <summary>True when the call sends G.711 silence instead of the test tone.</summary>
    public bool SilenceMedia => string.Equals(MediaMode, "Silence", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the call plays the demo prompt once and then sends silence.</summary>
    public bool PromptMedia => string.Equals(MediaMode, "Prompt", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the call collects keypad digits.</summary>
    public bool CollectMedia => string.Equals(MediaMode, "Collect", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the call records the caller's voice.</summary>
    public bool RecordMedia => string.Equals(MediaMode, "Record", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the call runs the demo flow: greeting, branch code, recording, goodbye.</summary>
    public bool DemoMedia => string.Equals(MediaMode, "Demo", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the address is in allowedPeers. An entry is a single address or a subnet in CIDR form.</summary>
    public bool IsAllowedPeer(IPAddress address)
    {
        foreach (var entry in AllowedPeers)
        {
            var slash = entry.IndexOf('/');
            if (slash < 0)
            {
                if (IPAddress.TryParse(entry, out var single) && single.Equals(address))
                {
                    return true;
                }

                continue;
            }

            if (!IPAddress.TryParse(entry[..slash], out var network) ||
                !int.TryParse(entry[(slash + 1)..], out var bits))
            {
                continue;
            }

            if (InSameSubnet(network, address, bits))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the called number from the INVITE is in acceptedNumbers.</summary>
    public bool IsAcceptedNumber(string? called)
        => !string.IsNullOrWhiteSpace(called) && AcceptedNumbers.Contains(called, StringComparer.Ordinal);

    private static bool IsValidPeerEntry(string entry)
    {
        var slash = entry.IndexOf('/');
        if (slash < 0)
        {
            return IPAddress.TryParse(entry, out _);
        }

        return IPAddress.TryParse(entry[..slash], out var network) &&
               int.TryParse(entry[(slash + 1)..], out var bits) &&
               bits >= 0 && bits <= network.GetAddressBytes().Length * 8;
    }

    private static bool InSameSubnet(IPAddress network, IPAddress address, int bits)
    {
        var networkBytes = network.GetAddressBytes();
        var addressBytes = address.GetAddressBytes();
        if (networkBytes.Length != addressBytes.Length)
        {
            return false;
        }

        var fullBytes = bits / 8;
        for (var i = 0; i < fullBytes; i++)
        {
            if (networkBytes[i] != addressBytes[i])
            {
                return false;
            }
        }

        var restBits = bits % 8;
        if (restBits == 0)
        {
            return true;
        }

        var mask = (byte)(0xFF << (8 - restBits));
        return (networkBytes[fullBytes] & mask) == (addressBytes[fullBytes] & mask);
    }
}
