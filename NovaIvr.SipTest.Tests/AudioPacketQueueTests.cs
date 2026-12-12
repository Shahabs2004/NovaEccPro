using NovaIvr.SipTest;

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

    [Fact]
    public void DrainPendingEmptyReturnsZero() => Assert.Equal(0, new AudioPacketQueue().DrainPending());

    [Fact]
    public async Task ReadAsyncZeroOnEmptyReturnsNull() => Assert.Null(await new AudioPacketQueue().ReadAsync(TimeSpan.Zero, CancellationToken.None));

    [Fact]
    public void TryWriteReturnsTrue() => Assert.True(new AudioPacketQueue().TryWrite(new AudioPacket(new byte[] { 1 }, 1, 1, DateTimeOffset.UtcNow, 0)));

    [Fact]
    public void IsHeldDefaultFalse() => Assert.False(new AudioPacketQueue().IsHeld);

    [Fact]
    public void WriterNotNull() => Assert.NotNull(new AudioPacketQueue().Writer);
}
