using NovaIvr.Telephony;

public class AudioPacketQueueTests
{
    [Fact]
    public void DrainPendingRemovesAll()
    {
        var q = new AudioPacketQueue();
        q.TryWrite(new AudioPacket(new byte[] { 1, 2 }, 100, 1, DateTimeOffset.UtcNow, 0));
        q.TryWrite(new AudioPacket(new byte[] { 3, 4 }, 200, 2, DateTimeOffset.UtcNow, 0));
        Assert.Equal(2, q.DrainPending());
        Assert.Equal(0, q.DrainPending());
    }

    [Fact]
    public async Task ReadAsyncZeroReturnsQueued()
    {
        var q = new AudioPacketQueue();
        q.TryWrite(new AudioPacket(new byte[] { 9 }, 700, 7, DateTimeOffset.UtcNow, 0));
        var r = await q.ReadAsync(TimeSpan.Zero, CancellationToken.None);
        Assert.NotNull(r);
        Assert.Equal((ushort)7, r!.Value.Sequence);
    }
}
