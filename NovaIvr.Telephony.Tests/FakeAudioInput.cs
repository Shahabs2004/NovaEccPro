using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

internal sealed class FakeAudioInput : IAudioInput
{
    private readonly TimeProvider _time;
    private readonly Queue<AudioPacket> _q = new();
    private readonly object _sync = new();
    public bool IsHeld { get; set; }

    public FakeAudioInput(TimeProvider time) => _time = time;

    /// <summary>How many packets are still waiting to be read.</summary>
    public int Pending
    {
        get { lock (_sync) { return _q.Count; } }
    }

    public void Enqueue(AudioPacket p) { lock (_sync) _q.Enqueue(p); }

    public void EnqueueSilence(int count, uint startTs, ushort startSeq, int payloadType = 0)
    {
        for (var i = 0; i < count; i++)
        {
            var payload = new byte[160];
            Array.Fill(payload, (byte)(payloadType == 8 ? ToneAudio.ALawSilence : ToneAudio.MuLawSilence));
            Enqueue(new AudioPacket(payload, startTs + (uint)(i * 160), (ushort)(startSeq + i), DateTimeOffset.UtcNow, payloadType));
        }
    }

    public async Task<AudioPacket?> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_q.Count > 0) return _q.Dequeue();
        }
        if (timeout <= TimeSpan.Zero) return null;
        try { await Task.Delay(timeout, _time, cancellationToken).ConfigureAwait(false); } catch (OperationCanceledException) { }
        lock (_sync)
        {
            if (_q.Count > 0) return _q.Dequeue();
        }
        return null;
    }

    public int DrainPending()
    {
        lock (_sync)
        {
            var count = _q.Count;
            _q.Clear();
            return count;
        }
    }
}
