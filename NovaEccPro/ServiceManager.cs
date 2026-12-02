using System.Diagnostics;
using System.Security.Principal;

namespace NovaEccPro;

public sealed record ServiceInfo(bool Installed, string State, string? Message);

/// <summary>Windows Service lifecycle handled through sc.exe (no installer project needed).</summary>
public static class ServiceManager
{
    public const string ServiceName = "NovaEccPro";
    public const string DisplayName = "NOVA ECC Pro (CUCM Caller ID)";

    public static string Description =>
        $"{AppPaths.ProductName} by {AppPaths.Author} - self-hosted CUCM External Call Control " +
        "caller-name provider. Serves its own HTTP endpoint, no IIS required.";

    public static bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    public static async Task<ServiceInfo> GetStatusAsync()
    {
        var (code, output) = await ScAsync("query", ServiceName);

        if (code != 0)
            return new ServiceInfo(false, "NotInstalled", output);

        var state = "Unknown";

        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("STATE", StringComparison.OrdinalIgnoreCase)) continue;

            var parts = trimmed.Split(':', 2);
            if (parts.Length < 2) continue;

            var tokens = parts[1].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length > 1) state = tokens[1];
        }

        return new ServiceInfo(true, state, null);
    }

    public static async Task<(bool Ok, string Message)> InstallAsync()
    {
        if (!IsElevated)
            return (false, "Administrator privileges are required. Start the app with 'Run as administrator'.");

        var exe = AppPaths.ExePath;
        var binPath = $"\"{exe}\" --service";
        var current = await GetStatusAsync();

        if (current.Installed)
        {
            await ScAsync("stop", ServiceName);
            var (code, output) = await ScAsync(
                "config", ServiceName, "binPath=", binPath, "start=", "auto", "DisplayName=", DisplayName);

            if (code != 0)
                return (false, $"Could not update the existing service: {output}");
        }
        else
        {
            var (code, output) = await ScAsync(
                "create", ServiceName,
                "binPath=", binPath,
                "start=", "auto",
                "DisplayName=", DisplayName,
                "obj=", "LocalSystem");

            if (code != 0)
                return (false, $"Could not create the service: {output}");

            await ScAsync("description", ServiceName, Description);
            await ScAsync("failure", ServiceName,
                "reset=", "86400",
                "actions=", "restart/5000/restart/10000/restart/30000");
        }

        await Task.Delay(500);

        var (startCode, startOutput) = await ScAsync("start", ServiceName);
        var started = startCode == 0 || startOutput.Contains("1056", StringComparison.Ordinal);

        return (started,
            started
                ? $"Service \"{DisplayName}\" installed and running from {exe}."
                : $"Service installed but could not start: {startOutput}");
    }

    public static async Task<(bool Ok, string Message)> UninstallAsync()
    {
        if (!IsElevated)
            return (false, "Administrator privileges are required. Start the app with 'Run as administrator'.");

        var status = await GetStatusAsync();
        if (!status.Installed) return (true, "The service is not installed.");

        await ScAsync("stop", ServiceName);
        await Task.Delay(1200);

        var (code, output) = await ScAsync("delete", ServiceName);
        return (code == 0, code == 0 ? "Service removed." : $"Could not remove the service: {output}");
    }

    public static async Task<(bool Ok, string Message)> ControlAsync(string action)
    {
        var (code, output) = await ScAsync(action, ServiceName);
        var ok = code == 0 || output.Contains("1056", StringComparison.Ordinal);
        return (ok, output);
    }

    /// <summary>
    /// Stops the service and waits until Windows reports it as stopped, so a following start
    /// never races the process that is still shutting down.
    /// </summary>
    public static async Task<(bool Ok, string Message)> StopAndWaitAsync(TimeSpan timeout)
    {
        var (code, output) = await ScAsync("stop", ServiceName);

        // 1056: already stopping/started, 1062: not started (nothing to stop).
        var accepted = code == 0 ||
                       output.Contains("1056", StringComparison.Ordinal) ||
                       output.Contains("1062", StringComparison.Ordinal);

        if (!accepted) return (false, output);

        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            var status = await GetStatusAsync();

            if (!status.Installed) return (false, status.Message ?? "The service is no longer installed.");

            if (string.Equals(status.State, "Stopped", StringComparison.OrdinalIgnoreCase))
                return (true, "Service stopped.");

            await Task.Delay(300);
        }

        return (false, $"The service did not report a stopped state within {timeout.TotalSeconds:0} seconds.");
    }

    private static async Task<(int Code, string Output)> ScAsync(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("sc.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo);
        if (process is null) return (-1, "Could not start sc.exe.");

        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        var output = (stdout + "\n" + stderr).Trim();
        return (process.ExitCode, output);
    }
}
