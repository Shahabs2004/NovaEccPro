using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

public sealed class KeyInputRaceTests
{
    [Fact]
    public async Task KeyPushedInSameTickAsTimeoutIsNeverLost()
    {
        for (var i = 0; i < 1000; i++)
        {
            var time = new FakeTimeProvider();
            var keys = new KeyInput(time);

            var waitTask = keys.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);

            if (i % 2 == 0)
            {
                keys.Push('5');
            }

            time.Advance(TimeSpan.FromSeconds(10));

            if (i % 2 != 0)
            {
                keys.Push('5');
            }

            // Pump any continuation that has not run yet.
            var guard = 0;
            while (!waitTask.IsCompleted && guard < 10)
            {
                time.Advance(TimeSpan.Zero);
                guard++;
            }

            if (waitTask.IsCompletedSuccessfully)
            {
                Assert.Equal('5', waitTask.Result);
            }
            else
            {
                // The timeout won; the key must still be queued (or, if it arrived in the
                // same tick, it was returned above). It must never be lost.
                try
                {
                    await waitTask;
                }
                catch (TimeoutException)
                {
                }

                // If the key was not returned, it must still be in the queue.
                if (!waitTask.IsCompletedSuccessfully)
                {
                    var queued = await keys.WaitAsync(TimeSpan.Zero, CancellationToken.None);
                    Assert.Equal('5', queued);
                }
            }
        }
    }
}
