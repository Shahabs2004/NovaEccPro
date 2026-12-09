using System.Text;

namespace NovaIvr.SipTest;

/// <summary>An SDP audio description we can read: address, port, payload types and direction.</summary>
public sealed class SdpAudioOffer
{
    public string ConnectionAddress { get; set; } = "";
    public int MediaPort { get; set; }
    public List<int> PayloadTypes { get; } = new();
    public Dictionary<int, string> Encoding { get; } = new();
    public int TelephoneEventPayloadType { get; set; } = -1;
    public bool SendOnly { get; set; }
    public bool Inactive { get; set; }

    public bool HasPcmu => PayloadTypes.Contains(0) || Encoding.Any(e => e.Value.Equals("PCMU", StringComparison.OrdinalIgnoreCase));

    public bool HasPcma => PayloadTypes.Contains(8) || Encoding.Any(e => e.Value.Equals("PCMA", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Reads an offer and writes our own SDP. Only what a G.711 test call needs.</summary>
public static class SdpHelper
{
    public static SdpAudioOffer? Parse(string? sdp)
    {
        if (string.IsNullOrWhiteSpace(sdp))
        {
            return null;
        }

        var offer = new SdpAudioOffer();
        var sessionAddress = "";
        var inAudio = false;

        foreach (var raw in sdp.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("m=", StringComparison.Ordinal))
            {
                inAudio = line.StartsWith("m=audio ", StringComparison.Ordinal);
                if (inAudio)
                {
                    var parts = line[8..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 1 && int.TryParse(parts[0], out var port))
                    {
                        offer.MediaPort = port;
                    }

                    for (var i = 3; i < parts.Length; i++)
                    {
                        if (int.TryParse(parts[i], out var payloadType))
                        {
                            offer.PayloadTypes.Add(payloadType);
                        }
                    }
                }

                continue;
            }

            if (line.StartsWith("c=IN IP4 ", StringComparison.Ordinal))
            {
                var address = line[9..].Trim();
                if (inAudio || sessionAddress.Length == 0)
                {
                    if (inAudio)
                    {
                        offer.ConnectionAddress = address;
                    }
                    else
                    {
                        sessionAddress = address;
                    }
                }

                continue;
            }

            if (line.StartsWith("a=rtpmap:", StringComparison.Ordinal))
            {
                var rest = line[9..];
                var space = rest.IndexOf(' ');
                if (space > 0 && int.TryParse(rest[..space], out var payloadType))
                {
                    var encoding = rest[(space + 1)..].Split('/')[0].Trim();
                    offer.Encoding[payloadType] = encoding;
                    if (inAudio && encoding.Equals("telephone-event", StringComparison.OrdinalIgnoreCase))
                    {
                        offer.TelephoneEventPayloadType = payloadType;
                    }
                }

                continue;
            }

            if (!inAudio)
            {
                continue;
            }

            switch (line)
            {
                case "a=sendonly":
                    offer.SendOnly = true;
                    break;
                case "a=inactive":
                    offer.Inactive = true;
                    break;
                case "a=sendrecv":
                case "a=recvonly":
                    offer.SendOnly = false;
                    offer.Inactive = false;
                    break;
            }
        }

        if (offer.ConnectionAddress.Length == 0)
        {
            offer.ConnectionAddress = sessionAddress;
        }

        return offer;
    }

    /// <summary>Our SDP. It names the codec we send and the telephone-event payload type.</summary>
    public static string Build(string mediaIp, int port, byte payloadType, string encodingName, byte telephoneEventPayloadType, string? direction = null)
    {
        var builder = new StringBuilder();
        builder.Append("v=0\r\n");
        builder.Append($"o=- {Random.Shared.Next(1, int.MaxValue)} 1 IN IP4 {mediaIp}\r\n");
        builder.Append("s=NOVA IVR SIP test\r\n");
        builder.Append($"c=IN IP4 {mediaIp}\r\n");
        builder.Append("t=0 0\r\n");
        builder.Append($"m=audio {port} RTP/AVP {payloadType} {telephoneEventPayloadType}\r\n");
        builder.Append($"a=rtpmap:{payloadType} {encodingName}/8000\r\n");
        builder.Append($"a=rtpmap:{telephoneEventPayloadType} telephone-event/8000\r\n");
        builder.Append($"a=fmtp:{telephoneEventPayloadType} 0-16\r\n");
        builder.Append(direction ?? "a=sendrecv");
        builder.Append("\r\n");
        return builder.ToString();
    }
}
