using System.Globalization;
using System.Reflection;

namespace NovaIvr.SipTest;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length > 1)
        {
            Console.Error.WriteLine("Usage: NovaIvr.SipTest.exe [settings.json]");
            Console.Error.WriteLine("Without an argument the program reads appsettings.json next to the program.");
            return 2;
        }

        var settingsPath = args.Length == 1
            ? args[0]
            : Path.Combine(AppContext.BaseDirectory, "appsettings.json");

        SipTestSettings settings;
        try
        {
            settings = SipTestSettings.Load(settingsPath);
            settings.Validate();
        }
        catch (SipTestConfigurationException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        var version = GetVersion();
        var logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");

        SipTestServer server;
        try
        {
            server = new SipTestServer(settings, logDirectory);
        }
        catch (SipTestConfigurationException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        PrintStartup(version, settingsPath, settings, server.Log.FilePath);

        try
        {
            server.Start();
        }
        catch (SipTestConfigurationException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            server.Log.Error(ex.Message);
            server.Dispose();
            return 1;
        }

        Console.WriteLine("Press Ctrl+C to stop.");
        Console.WriteLine("This program never places a call and never transfers. It waits for CUCM to call it.");

        using var serverToDispose = server;
        var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stop.TrySetResult(true);
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.TrySetResult(true);

        await stop.Task;
        await server.StopAsync();
        return 0;
    }

    public static string GetVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            return plus < 0 ? informational : informational[..plus];
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    private static void PrintStartup(string version, string settingsPath, SipTestSettings settings, string? logFilePath)
    {
        Console.WriteLine($"NOVA IVR SIP test {version}");
        Console.WriteLine($"Settings file: {Path.GetFullPath(settingsPath)}");
        Console.WriteLine($"  listen: {settings.ListenIp}:{settings.SipPort} (UDP)");
        if (settings.ListenIp == "0.0.0.0")
        {
            Console.WriteLine("  listen address 0.0.0.0 means every IPv4 address of this computer");
        }

        Console.WriteLine($"  media address in SDP: {settings.MediaIp}");
        Console.WriteLine($"  RTP ports: {settings.RtpPortStart}-{settings.RtpPortEnd}");
        Console.WriteLine($"  allowed peers: {string.Join(", ", settings.AllowedPeers)}");
        Console.WriteLine($"  accepted numbers: {string.Join(", ", settings.AcceptedNumbers)} (other numbers get 404)");
        Console.WriteLine(settings.SilenceMedia
            ? "  media mode: Silence (G.711 silence, no tone)"
            : $"  media mode: TestTone ({settings.ToneFrequency} Hz, {settings.ToneOnMilliseconds} ms on, {settings.ToneOffMilliseconds} ms off, repeating)");
        Console.WriteLine($"  key values in the log: {settings.LogKeyValues}");
        Console.WriteLine($"  max call length: {settings.MaxCallSeconds} s");
        Console.WriteLine($"  max concurrent calls: {settings.MaxConcurrentCalls}");
        Console.WriteLine($"  log level: {settings.LogLevel}");
        Console.WriteLine($"Log file: {logFilePath ?? "(console only)"}");
    }
}
