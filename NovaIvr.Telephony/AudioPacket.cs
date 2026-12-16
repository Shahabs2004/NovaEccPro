namespace NovaIvr.Telephony;

/// <summary>One RTP audio packet handed to the recorder. The payload is an owned copy.</summary>
public readonly struct AudioPacket
{
    public AudioPacket(byte[] payload, uint timestamp, ushort sequence, DateTimeOffset receivedAt, int payloadType)
    {
        Payload = payload;
        Timestamp = timestamp;
        Sequence = sequence;
        ReceivedAt = receivedAt;
        PayloadType = payloadType;
    }

    public byte[] Payload { get; }
    public uint Timestamp { get; }
    public ushort Sequence { get; }
    public DateTimeOffset ReceivedAt { get; }
    public int PayloadType { get; }
}

/// <summary>The audio that one call receives. Only audio packets (payload type 0 or 8) are offered.</summary>
public interface IAudioInput
{
    /// <summary>True while the caller is on hold: no audio is written and timers pause.</summary>
    bool IsHeld { get; }

    /// <summary>Waits for the next audio packet, up to <paramref name="timeout"/>. Returns null on timeout.</summary>
    Task<AudioPacket?> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>Removes every queued audio packet without waiting. Returns how many were removed.</summary>
    int DrainPending();
}
