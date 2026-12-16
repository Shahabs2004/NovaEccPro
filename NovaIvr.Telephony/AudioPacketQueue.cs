using System.Threading.Channels;

namespace NovaIvr.Telephony;

internal sealed class AudioPacketQueue : IAudioInput
{
    private readonly Channel<AudioPacket> _channel;

    public AudioPacketQueue(int capacity = 256)
        : this(Channel.CreateBounded<AudioPacket>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        }))
    {
    }

    public AudioPacketQueue(Channel<AudioPacket> channel)
    {
        _channel = channel;
    }

    public ChannelWriter<AudioPacket> Writer => _channel.Writer;

    public bool IsHeld { get; set; }

    public ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default) =>
        _channel.Writer.WaitToWriteAsync(cancellationToken);

    public bool TryWrite(AudioPacket packet) => _channel.Writer.TryWrite(packet);

    public async Task<AudioPacket?> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (timeout <= TimeSpan.Zero)
        {
            if (_channel.Reader.TryRead(out var packet)) return packet;
            return null;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            if (await _channel.Reader.WaitToReadAsync(timeoutCts.Token).ConfigureAwait(false))
            {
                if (_channel.Reader.TryRead(out var packet)) return packet;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }

        return null;
    }

    public int DrainPending()
    {
        var count = 0;
        while (_channel.Reader.TryRead(out _)) count++;
        return count;
    }
}