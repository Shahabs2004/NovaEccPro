using System.Globalization;
using System.Reflection;
using NovaIvr.Telephony;

namespace NovaIvr.SipTest;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var arguments = new List<string>(args);
        var makeSampleAudio = arguments.Remove("--make-sample-audio");

        if (arguments.Count > 1)
        {
            Console.Error.WriteLine("Usage: NovaIvr.SipTest.exe [--make-sample-audio] [settings.json]");
            Console.Error.WriteLine("Without a settings file the program reads appsettings.json next to the program.");
            Console.Error.WriteLine("--make-sample-audio writes the four placeholder WAV files into the audio folder and stops.");
            return 2;
        }

        var settingsPath = arguments.Count == 1
            ? arguments[0]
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

        if (makeSampleAudio)
        {
            return MakeSampleAudio(settings);
        }

                var version = GetVersion();
        var logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");

        // Startup check for the recordings folder.
        try
        {
            var recFolder = settings.RecordingsFolder;
            var root = Path.IsPathRooted(recFolder) ? Path.GetFullPath(recFolder) : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, recFolder));
            Directory.CreateDirectory(root);
            var testFile = Path.Combine(root, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(testFile, "ok");
            File.Delete(testFile);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: the recordings folder cannot be created or written: {ex.Message}");
            return 1;
        }

        // Stale *.part files are left by a recording that was interrupted. Warn, never delete.
        var stalePartCount = 0;
        try
        {
            var recRoot = Path.IsPathRooted(settings.RecordingsFolder)
                ? Path.GetFullPath(settings.RecordingsFolder)
                : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, settings.RecordingsFolder));
            stalePartCount = Directory.GetFiles(recRoot, "*.part", SearchOption.AllDirectories).Length;
        }
        catch
        {
        }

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

        if (stalePartCount > 0)
        {
            var message = $"there are {stalePartCount} stale recording file(s) (*.part) in the recordings folder. A recording was interrupted. They are not deleted automatically.";
            Console.WriteLine($"Warning: {message}");
            try { server.Log.Warn(message); } catch { }
        }

        PrintStartup(version, settingsPath, settings, server.Log.FilePath, server.Prompts, server.Prompts.Scan());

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

    /// <summary>Writes the four placeholder prompts into the audio folder and returns the exit code.</summary>
    private static int MakeSampleAudio(SipTestSettings settings)
    {
        var folder = new PromptLibrary(settings.AudioFolder, settings.MaxPromptSeconds).Folder;
        try
        {
            var written = SampleAudio.EnsureFiles(folder);
            Console.WriteLine($"Audio folder: {folder}");
            if (written.Count == 0)
            {
                Console.WriteLine("All four sample prompts are already there. No file was changed.");
            }
            else
            {
                foreach (var name in written)
                {
                    Console.WriteLine($"Wrote {Path.Combine(folder, name)}");
                }
            }

            Console.WriteLine($"Names: {string.Join(", ", SampleAudio.FileNames)}");
            Console.WriteLine("These are placeholders: 1, 2, 3 and 4 short beeps. Replace them with real recordings under the same names.");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error: the sample prompts cannot be written to '{folder}': {ex.Message}");
            return 1;
        }
    }

    private static void PrintStartup(
        string version,
        string settingsPath,
        SipTestSettings settings,
        string? logFilePath,
        PromptLibrary prompts,
        IReadOnlyList<PromptFileStatus> promptFiles)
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
                Console.WriteLine(settings.PromptMedia
            ? $"  media mode: Prompt (plays '{settings.DemoPrompt}' once, then G.711 silence)"
            : settings.SilenceMedia
                ? "  media mode: Silence (G.711 silence, no tone)"
                : settings.CollectMedia
                    ? $"  media mode: Collect (collects keypad digits, then plays '{settings.GoodbyePrompt}')"
                    : settings.RecordMedia
                        ? $"  media mode: Record (records the caller's voice, then plays '{settings.GoodbyePrompt}')"
                        : settings.DemoMedia
                            ? $"  media mode: Demo (greeting, branch code, recording, goodbye)"
                            : $"  media mode: TestTone ({settings.ToneFrequency} Hz, {settings.ToneOnMilliseconds} ms on, {settings.ToneOffMilliseconds} ms off, repeating)");
        Console.WriteLine($"  hang up after goodbye: {(settings.HangUpAfterGoodbye ? "yes" : "no")}, delay {settings.HangUpDelayMilliseconds} ms (Record and Collect modes only)");


        var validPrompts = promptFiles.Count(file => file.IsValid);
        Console.WriteLine($"  audio folder: {prompts.Folder}");
        Console.WriteLine($"  demo prompt: {settings.DemoPrompt}");
        Console.WriteLine($"  max prompt length: {settings.MaxPromptSeconds} s");
        Console.WriteLine($"  prompt files: {validPrompts} valid of {promptFiles.Count} WAV files in the audio folder");
        foreach (var file in promptFiles.Where(file => file.IsValid))
        {
            Console.WriteLine($"    {file.Name}: {file.Duration.TotalSeconds:F1} s");
        }

        foreach (var file in promptFiles.Where(file => !file.IsValid))
        {
            Console.WriteLine($"    {file.Name}: INVALID, {file.Reason}");
        }
                if (settings.CollectMedia)
        {
            Console.WriteLine($"  collect prompt: {settings.CollectPrompt}");
            Console.WriteLine($"  collect retry prompt: {settings.CollectRetryPrompt}");
            Console.WriteLine($"  goodbye prompt: {settings.GoodbyePrompt}");
            Console.WriteLine($"  collect min/max digits: {settings.CollectMinDigits}/{settings.CollectMaxDigits}");
            Console.WriteLine($"  collect end key: {(settings.CollectEndKey.Length == 0 ? "none" : settings.CollectEndKey)}");
            Console.WriteLine($"  collect timeouts: first {settings.CollectFirstDigitTimeoutSeconds}s, between {settings.CollectInterDigitTimeoutSeconds}s");
            Console.WriteLine($"  collect retries: {settings.CollectRetries}");
        }

        if (settings.RecordMedia)
        {
            var recRoot = Path.IsPathRooted(settings.RecordingsFolder) ? Path.GetFullPath(settings.RecordingsFolder) : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, settings.RecordingsFolder));
            long free = 0;
            try { free = new DriveInfo(Path.GetPathRoot(recRoot)!).AvailableFreeSpace; } catch { }
            Console.WriteLine($"  record prompt: {settings.RecordPrompt}");
            Console.WriteLine($"  record retry prompt: {settings.RecordRetryPrompt}");
            Console.WriteLine($"  goodbye prompt: {settings.GoodbyePrompt}");
            Console.WriteLine($"  recordings folder: {recRoot}");
            Console.WriteLine($"  free space: {free / (1024 * 1024)} MB");
            Console.WriteLine($"  record max/min seconds: {settings.RecordMaxSeconds}/{settings.RecordMinSeconds}");
            Console.WriteLine($"  record silence timeouts: silence {settings.RecordSilenceTimeoutSeconds}s, initial {settings.RecordInitialSilenceTimeoutSeconds}s");
            Console.WriteLine($"  record threshold: {settings.RecordSilenceThresholdDb} dBFS");
            Console.WriteLine($"  record end key: {(settings.RecordEndKey.Length == 0 ? "none" : settings.RecordEndKey)}");
            Console.WriteLine($"  record retries: {settings.RecordRetries}");
            Console.WriteLine($"  record start beep: {settings.RecordStartBeep}");
            Console.WriteLine($"  min free disk: {settings.MinFreeDiskMegabytes} MB");
        }


        Console.WriteLine($"  key values in the log: {settings.LogKeyValues}");
        Console.WriteLine($"  max call length: {settings.MaxCallSeconds} s");
        Console.WriteLine($"  max concurrent calls: {settings.MaxConcurrentCalls}");
        Console.WriteLine($"  log level: {settings.LogLevel}");
        Console.WriteLine($"Log file: {logFilePath ?? "(console only)"}");
    }
}
