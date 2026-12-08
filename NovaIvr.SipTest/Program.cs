using NovaIvr.SipTest;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Usage: NovaIvr.SipTest <settings.json>");
            Console.Error.WriteLine("Example: NovaIvr.SipTest sip-test.local.json");
            return 2;
        }

        SipTestSettings settings;
        short[] prompt;
        try
        {
            settings = SipTestSettings.Load(args[0]);
            settings.Validate();
            prompt = PromptAudio.Resolve(settings.PromptWav);
            if (string.IsNullOrWhiteSpace(settings.PromptWav))
            {
                Console.WriteLine("No promptWav is set. A generated 1 kHz tone is played instead.");
            }
        }
        catch (SipTestConfigurationException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        // The log folder sits next to the settings file.
        var logDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0])) ?? ".", "logs");

        SipTestServer server;
        try
        {
            server = new SipTestServer(settings, prompt, logDirectory);
            server.Start();
        }
        catch (SipTestConfigurationException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Trace file: {server.Log.FilePath}");
        Console.WriteLine("Press Ctrl+C to stop.");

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
}
