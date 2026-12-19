using System.Runtime.Versioning;

namespace NovaIvr.Engine;

/// <summary>
/// Waits for in-flight calls to drain during a graceful stop. Used by EngineRuntime.StopAsync so
/// the console and the Windows service share one implementation.
/// </summary>
public static class GracefulStop
{
    /// <summary>
    /// Waits until <paramref name="activeCount"/> reports zero, or until <paramref name="waitSeconds"/>
    /// seconds have passed. A value of zero means no waiting. The supplied time provider supplies
    /// both the clock and the delay, so tests can run without real sleeping.
    /// </summary>
    public static async Task WaitAsync(
        Func<int> activeCount,
        int waitSeconds,
        TimeProvider timeProvider,
        CancellationToken cancellationToken,
        Func<TimeSpan, Task>? requestAdditionalTime = null)
    {
        if (waitSeconds <= 0)
        {
            return;
        }

        var deadline = timeProvider.GetUtcNow().AddSeconds(waitSeconds);
        var poll = TimeSpan.FromMilliseconds(100);

        while (activeCount() > 0 && timeProvider.GetUtcNow() < deadline)
        {
            var remaining = deadline - timeProvider.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            var delay = remaining < poll ? remaining : poll;
            if (delay <= TimeSpan.Zero)
            {
                break;
            }

            if (requestAdditionalTime != null)
            {
                try
                {
                    await requestAdditionalTime(remaining + TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                }
                catch
                {
                    // Never let an SCM callback abort the wait.
                }
            }

            try
            {
                await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
        }
    }
}