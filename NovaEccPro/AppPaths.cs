namespace NovaEccPro;

internal static class AppPaths
{
    public const string ProductName = "NOVA ECC Pro";
    public const string Author = "Shahab Sadeghi";

    public static string Root => ResolveRoot();
    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string LogDirectory => Path.Combine(Root, "logs");
    public static string WwwRoot => Path.Combine(AppContext.BaseDirectory, "wwwroot");
    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "NovaEccPro.exe");

    public static void EnsureFolders()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogDirectory);
    }

    private static string ResolveRoot()
    {
        // Tests and special installs can point at another folder without changing the default.
        var overrideFolder = Environment.GetEnvironmentVariable("NOVAECC_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overrideFolder))
        {
            var root = overrideFolder!.Trim();
            Directory.CreateDirectory(root);
            return root;
        }

        // Shared location so console and service modes read the same settings file.
        var programData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "NovaEccPro");

        try
        {
            Directory.CreateDirectory(programData);
            var probe = Path.Combine(programData, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);

            // Migrate a settings file left by an older per-user (LocalAppData) build.
            var legacy = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NovaEccPro", "settings.json");
            var current = Path.Combine(programData, "settings.json");
            if (!File.Exists(current) && File.Exists(legacy))
            {
                try { File.Copy(legacy, current, overwrite: false); } catch { }
            }

            return programData;
        }
        catch
        {
            // Fall back to the application folder (shared by console + service) instead of
            // a per-user folder, which would diverge between the two run modes.
            return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}

internal static class AppInfo
{
    public static string Version =>
        typeof(AppInfo).Assembly.GetName().Version is { } version
            ? $"{version.Major}.{version.Minor}.{version.Build}"
            : "1.0.0";
}

/// <summary>Process-wide runtime facts shared with the dashboard API.</summary>
public sealed class AppRuntime
{
    public DateTime StartedUtc { get; } = DateTime.UtcNow;
    public bool IsService { get; set; }
    public string EccPath { get; set; } = "/ecc";
    public string[] Endpoints { get; set; } = Array.Empty<string>();
    public string BindAddress { get; set; } = "0.0.0.0";
}
