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
/// run inside StartAsync, so the service reports Running only after they pass. Additional start
/// time is requested from the SCM for slow database checks.
/// </summary>
internal sealed class EngineHostedService : IHostedService
{
    private readonly EngineServiceContext _context;
    private readonly IHostLifetime _lifetime;
    private EngineRuntime? _runtime;

    public EngineHostedService(EngineServiceContext context, IHostLifetime lifetime)
    {
        _context = context;
        _lifetime = lifetime;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_lifetime is WindowsServiceLifetime wsl)
        {
            try
            {
                wsl.RequestAdditionalTime(TimeSpan.FromSeconds(120));
            }
            catch
            {
            }
        }

        try
        {
            _runtime = await EngineRuntime.StartAsync(_context.SettingsPath, true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            EngineEventLog.WriteError($"NovaIvr.Engine failed to start: {ex.Message}");
            throw;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_runtime != null)
        {
            Func<TimeSpan, Task>? requestAdditional = null;
            if (_lifetime is WindowsServiceLifetime wsl)
            {
                requestAdditional = ts =>
                {
                    try
                    {
                        wsl.RequestAdditionalTime(ts);
                    }
                    catch
                    {
                    }

                    return Task.CompletedTask;
                };
            }

            await _runtime.StopAsync(requestAdditional).ConfigureAwait(false);
        }
    }
}