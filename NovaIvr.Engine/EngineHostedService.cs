using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;

using System.Runtime.Versioning;

namespace NovaIvr.Engine;

[SupportedOSPlatform("windows")]

internal sealed class EngineServiceContext
{
    public string SettingsPath { get; }
    public EngineServiceContext(string settingsPath) => SettingsPath = settingsPath;
}

/// <summary>
/// IHostedService that runs the engine inside the generic host / Windows Service. Startup checks
/// run inside StartAsync, so the service reports Running only after they pass. While the service
/// waits for a transient database failure, additional start time is requested from the SCM in slices.
/// </summary>
internal sealed class EngineHostedService : IHostedService
{
    private readonly EngineServiceContext _context;
    private readonly IHostLifetime _lifetime;
    private readonly IHostApplicationLifetime? _applicationLifetime;
    private EngineRuntime? _runtime;
    private CancellationTokenSource? _startCts;

    public EngineHostedService(
        EngineServiceContext context,
        IHostLifetime lifetime,
        IHostApplicationLifetime? applicationLifetime = null)
    {
        _context = context;
        _lifetime = lifetime;
        _applicationLifetime = applicationLifetime;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _applicationLifetime?.ApplicationStopping ?? CancellationToken.None);
        _startCts = linked;
        var hooks = new EngineStartHooks
        {
            RequestAdditionalTime = RequestAdditionalTime,
        };

        try
        {
            _runtime = await EngineRuntime.StartAsync(_context.SettingsPath, true, linked.Token, hooks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // Stop requested during start: end cleanly, with no error logged as a failure.
            return;
        }
        catch (Exception ex)
        {
            if (ex is not EngineDatabaseStartWaitException)
            {
                EngineEventLog.WriteError($"NovaIvr.Engine failed to start: {ex.Message}");
            }

            throw;
        }
        finally
        {
            _startCts = null;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            _startCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        if (_runtime != null)
        {
            Func<TimeSpan, Task>? requestAdditional = null;
            if (_lifetime is WindowsServiceLifetime)
            {
                requestAdditional = ts =>
                {
                    RequestAdditionalTime(ts);
                    return Task.CompletedTask;
                };
            }

            await _runtime.StopAsync(requestAdditional).ConfigureAwait(false);
        }
    }

    private bool RequestAdditionalTime(TimeSpan time)
    {
        if (_lifetime is WindowsServiceLifetime wsl)
        {
            try
            {
                wsl.RequestAdditionalTime(time);
                return true;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }
}
