using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Net.Sockets;
using NovaEccPro;
using NovaEccPro.Data;
using NovaEccPro.Web;
using Microsoft.Extensions.Hosting.WindowsServices;

internal static class Program
{
    // New builds ship new dashboard files; browsers must revalidate them instead of reusing a cached copy.
    private static readonly HashSet<string> NoCacheStaticFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "index.html", "login.html", "app.js", "styles.css"
    };

    private static async Task<int> Main(string[] args)
    {
        AppPaths.EnsureFolders();

        var command = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;

        try
        {
            switch (command)
            {
                case "help":
                case "--help":
                case "-h":
                case "-?":
                case "/?":
                    PrintHelp();
                    return 0;

                case "--version":
                case "version":
                    Console.WriteLine($"{AppPaths.ProductName} {AppInfo.Version} by {AppPaths.Author}");
                    return 0;

                case "--install":
                case "install":
                    return await InstallServiceAsync();

                case "--uninstall":
                case "uninstall":
                    return await UninstallServiceAsync();

                case "--start":
                case "--stop":
                    return await ControlServiceAsync(command);

                case "--status":
                    return await ServiceStatusAsync();

                case "--import":
                case "import":
                    return await ImportFromCommandLineAsync(args);

                default:
                    await RunServerAsync(args);
                    return 0;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Fatal: " + ex.Message);
            return 1;
        }
    }

    private static async Task RunServerAsync(string[] args)
    {
        var settingsStore = SettingsStore.Load();
        ApplyCommandLineOverrides(settingsStore.Current, args);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });

        builder.Host.UseWindowsService(options => options.ServiceName = ServiceManager.ServiceName);

        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(options =>
        {
            options.SingleLine = true;
            options.TimestampFormat = "HH:mm:ss ";
        });
        builder.Logging.AddProvider(new FileLoggerProvider(AppPaths.LogDirectory));
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Information);

        var settings = settingsStore.Current;
        PhoneNormalizer.Configure(settings.Lookup.CountryCode,
            settings.Lookup.TrunkPrefix, settings.Lookup.InternationalPrefix);

        var bindAddress = ResolveBindAddress(settings);
        builder.WebHost.UseUrls(BuildListenUrls(bindAddress, settings.Http.Port));

        builder.Services.AddSingleton(settingsStore);
        builder.Services.AddSingleton<AppRuntime>();
        builder.Services.AddSingleton<Database>();
        builder.Services.AddSingleton<RequestLog>();
        builder.Services.AddSingleton<CallRuleStore>();
        builder.Services.AddSingleton<EccHandler>();
        builder.Services.AddSingleton<CucmAxlClient>();
        builder.Services.AddSingleton<CucmUdsClient>();
        builder.Services.AddSingleton<CucmDirectoryCache>();
        builder.Services.AddSingleton<CucmRefreshSignal>();
        builder.Services.AddSingleton<CucmRefreshStatus>();
        builder.Services.AddSingleton<CucmCalledNameResolver>();
        builder.Services.AddSingleton<CalledNameResolutionQueue>();
        builder.Services.AddHostedService<CucmBackgroundService>();
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<PortalKeyGate>();

        var app = builder.Build();

        var runtime = app.Services.GetRequiredService<AppRuntime>();
        runtime.IsService = WindowsServiceHelpers.IsWindowsService();
        runtime.EccPath = settings.Http.EccPath;
        runtime.BindAddress = bindAddress;
        runtime.Endpoints = BuildEndpoints(settings.Http);

        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("NovaEccPro");

        if (!string.IsNullOrEmpty(settingsStore.SuiteDefaultsPath))
            logger.LogInformation("Defaults from suite.json ({Path})", settingsStore.SuiteDefaultsPath);

        if (!runtime.IsService) PrintBanner(settings, runtime, settingsStore.SuiteDefaultsPath);

        app.UseDefaultFiles();
        app.Use(RequireDashboardLoginAsync);
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                if (!NoCacheStaticFiles.Contains(context.File.Name)) return;

                context.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
                context.Context.Response.Headers.Pragma = "no-cache";
                context.Context.Response.Headers.Expires = "0";
            }
        });
        app.Use(RequireDashboardTokenAsync);

        ApiEndpoints.Map(app);

        var ecc = app.Services.GetRequiredService<EccHandler>();
        app.MapMethods(settings.Http.EccPath, new[] { "GET", "POST", "HEAD" }, ecc.HandleAsync);

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            logger.LogInformation("{Product} {Version} is listening on {Urls}",
                AppPaths.ProductName, AppInfo.Version, string.Join(", ", app.Urls));
            foreach (var endpoint in runtime.Endpoints)
                logger.LogInformation("CUCM endpoint: {Endpoint}", endpoint);
        });

        // First run: create the database and schema when it is missing. Never crash the service for SQL.
        _ = Task.Run(async () =>
        {
            try
            {
                var database = app.Services.GetRequiredService<Database>();
                var (ok, message) = await database.EnsureCreatedAsync();
                if (ok) logger.LogInformation("{Message}", message);
                else logger.LogWarning("Database check: {Message}", message);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Background database check failed");
            }
        });

        await app.RunAsync();
    }

    /// <summary>
    /// Gates the dashboard and every /api route behind the sign-in cookie. The CUCM endpoint
    /// path from settings and the sign-in page itself stay public.
    /// </summary>
    internal static async Task RequireDashboardLoginAsync(HttpContext context, Func<Task> next)
    {
        if (IsPortalAuthenticated(context) || IsPublicRequest(context) || DashboardAuth.HasSession(context.Request))
        {
            await next();
            return;
        }

        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { ok = false, error = "Sign in required." });
            return;
        }

        context.Response.Redirect("login.html");
    }

    internal static bool IsPublicRequest(HttpContext context)
    {
        var path = context.Request.Path;

        if (path.StartsWithSegments("/login.html") ||
            path.StartsWithSegments("/styles.css") ||
            path.StartsWithSegments("/logo.png") ||
            path.StartsWithSegments("/favicon.ico") ||
            path.StartsWithSegments("/api/login") ||
            path.StartsWithSegments("/api/logout"))
            return true;

        // CUCM posts to the path from settings; the phones must reach it without signing in.
        var settings = context.RequestServices.GetRequiredService<SettingsStore>().Current;
        var eccPath = string.IsNullOrWhiteSpace(settings.Http.EccPath) ? "/ecc" : settings.Http.EccPath.Trim();
        if (!eccPath.StartsWith('/')) eccPath = "/" + eccPath;
        eccPath = eccPath.TrimEnd('/');
        if (eccPath.Length == 0) return false;

        var requestPath = (path.Value ?? string.Empty).TrimEnd('/');
        return string.Equals(requestPath, eccPath, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsPortalAuthenticated(HttpContext context)
    {
        var gate = context.RequestServices.GetRequiredService<PortalKeyGate>();
        var store = context.RequestServices.GetRequiredService<SettingsStore>();
        var provided = context.Request.Headers.TryGetValue("X-Nova-Portal-Key", out var v)
            ? v.ToString()
            : null;
        return gate.IsPortalAuthenticated(provided, store.Current.Security.PortalKeyHash, context.Connection.RemoteIpAddress);
    }

    internal static async Task RequireDashboardTokenAsync(HttpContext context, Func<Task> next)
    {
        if (IsPortalAuthenticated(context))
        {
            await next();
            return;
        }

        var store = context.RequestServices.GetRequiredService<SettingsStore>();
        var token = store.Current.Security.DashboardToken;

        if (string.IsNullOrWhiteSpace(token) ||
            !context.Request.Path.StartsWithSegments("/api") ||
            context.Request.Path.StartsWithSegments("/api/ping"))
        {
            await next();
            return;
        }

        var provided = context.Request.Headers["X-Dashboard-Token"].ToString();
        if (string.Equals(provided, token, StringComparison.Ordinal))
        {
            await next();
            return;
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { ok = false, error = "Dashboard token required." });
    }

    private static void ApplyCommandLineOverrides(AppSettings settings, string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--port" when int.TryParse(args[i + 1], out var port) && port is > 0 and < 65536:
                    settings.Http.Port = port;
                    i++;
                    break;

                case "--bind":
                    settings.Http.BindAddress = args[i + 1];
                    i++;
                    break;
            }
        }
    }

    private static string[] BuildEndpoints(HttpSettings http)
    {
        var path = http.EccPath.StartsWith('/') ? http.EccPath : "/" + http.EccPath;
        var endpoints = new List<string> { $"http://{Environment.MachineName}:{http.Port}{path}" };

        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up) continue;
                if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (var address in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(address.Address)) continue;

                    var url = $"http://{address.Address}:{http.Port}{path}";
                    if (!endpoints.Contains(url)) endpoints.Add(url);
                }
            }
        }
        catch
        {
            // Interface enumeration is best effort.
        }

        return endpoints.ToArray();
    }

    internal static string ResolveBindAddress(AppSettings settings)
        => ResolveBindAddress(settings, GetLocalIPv4Addresses());

    internal static string ResolveBindAddress(AppSettings settings, IEnumerable<string> localAddresses)
    {
        var code = settings.Registration.Code?.Trim();
        if (string.IsNullOrWhiteSpace(code)) return "127.0.0.1";

        const string salt = "NovaEccPro";
        foreach (var ip in localAddresses)
        {
            if (MatchesRegistrationCode(ip, code, salt)) return ip;
        }

        return "127.0.0.1";
    }

    /// <summary>
    /// The listen urls for the resolved address. A non-loopback address also listens on
    /// 127.0.0.1 on the same port, so the Nova portal can reach ECC over loopback.
    /// </summary>
    internal static string BuildListenUrls(string resolvedAddress, int port)
    {
        if (IPAddress.TryParse(resolvedAddress, out var ip) &&
            ip.AddressFamily == AddressFamily.InterNetwork &&
            !IPAddress.IsLoopback(ip))
        {
            return $"http://{resolvedAddress}:{port};http://127.0.0.1:{port}";
        }

        return $"http://{resolvedAddress}:{port}";
    }

    private static bool MatchesRegistrationCode(string ip, string code, string salt)
    {
        code = code.ToLowerInvariant();
        foreach (var candidate in new[] { ip + salt, salt + ip })
        {
            using var md5 = MD5.Create();
            var hash = md5.ComputeHash(Encoding.UTF8.GetBytes(candidate));
            if (Convert.ToHexString(hash).ToLowerInvariant() == code) return true;
        }
        return false;
    }

    internal static IEnumerable<string> GetLocalIPv4Addresses()
    {
        var result = new List<string>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up) continue;

                foreach (var address in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (address.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                    var ip = address.Address.ToString();
                    if (!result.Contains(ip)) result.Add(ip);
                }
            }
        }
        catch
        {
            // Best effort.
        }

        if (result.Count == 0) result.Add("127.0.0.1");
        return result;
    }

    private static void PrintBanner(AppSettings settings, AppRuntime runtime, string? suiteDefaultsPath = null)
    {
        Console.WriteLine();
        Console.WriteLine($"  {AppPaths.ProductName} {AppInfo.Version}  -  CUCM External Call Control");
        Console.WriteLine($"  Programmer: {AppPaths.Author}");
        Console.WriteLine(new string('-', 72));
        Console.WriteLine($"  Mode          : {settings.Mode}");
        Console.WriteLine($"  SQL Server    : {settings.Sql.Server} / {settings.Sql.Database}");
        if (!string.IsNullOrEmpty(suiteDefaultsPath))
            Console.WriteLine($"  Defaults from suite.json ({suiteDefaultsPath})");
        Console.WriteLine($"  Listening     : {BuildListenUrls(runtime.BindAddress, settings.Http.Port)}");
        Console.WriteLine($"  Dashboard     : http://localhost:{settings.Http.Port}/");

        foreach (var endpoint in runtime.Endpoints)
            Console.WriteLine($"  CUCM endpoint : {endpoint}");

        Console.WriteLine(new string('-', 72));
        Console.WriteLine("  Press Ctrl+C to stop. Run with --help for install/uninstall options.");
        Console.WriteLine();
    }

    private static void PrintHelp()
    {
        Console.WriteLine();
        Console.WriteLine($"{AppPaths.ProductName} {AppInfo.Version} — CUCM caller-name provider");
        Console.WriteLine($"Programmer: {AppPaths.Author}");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  NovaEccPro.exe                      Start (console mode, dashboard on the configured port)");
        Console.WriteLine("  NovaEccPro.exe --service            Start as a Windows Service (used by the SCM)");
        Console.WriteLine("  NovaEccPro.exe --install            Install + start the Windows Service (admin)");
        Console.WriteLine("  NovaEccPro.exe --uninstall          Remove the Windows Service (admin)");
        Console.WriteLine("  NovaEccPro.exe --start | --stop     Control the installed service (admin)");
        Console.WriteLine("  NovaEccPro.exe --status             Show service state");
        Console.WriteLine("  NovaEccPro.exe --import <file.csv>  Import contacts (Number,Name)");
        Console.WriteLine("  NovaEccPro.exe --port <n>           Override the port for this console run");
        Console.WriteLine("  NovaEccPro.exe --bind <address>     Override the bind address for this console run");
        Console.WriteLine("  NovaEccPro.exe --version | --help");
        Console.WriteLine();
        Console.WriteLine($"Settings and logs live in {AppPaths.Root}");
        Console.WriteLine();
    }

    private static async Task<int> InstallServiceAsync()
    {
        var (ok, message) = await ServiceManager.InstallAsync();
        Console.WriteLine(message);
        return ok ? 0 : 1;
    }

    private static async Task<int> UninstallServiceAsync()
    {
        var (ok, message) = await ServiceManager.UninstallAsync();
        Console.WriteLine(message);
        return ok ? 0 : 1;
    }

    private static async Task<int> ControlServiceAsync(string command)
    {
        var action = command == "--start" ? "start" : "stop";
        var (ok, message) = await ServiceManager.ControlAsync(action);
        Console.WriteLine(message);
        return ok ? 0 : 1;
    }

    private static async Task<int> ServiceStatusAsync()
    {
        var info = await ServiceManager.GetStatusAsync();
        Console.WriteLine($"Service  : {ServiceManager.DisplayName} ({ServiceManager.ServiceName})");
        Console.WriteLine($"Installed: {(info.Installed ? "yes" : "no")}");
        Console.WriteLine($"State    : {info.State}");
        Console.WriteLine($"Elevated : {(ServiceManager.IsElevated ? "yes" : "no")}");
        return info.Installed ? 0 : 2;
    }

    private static async Task<int> ImportFromCommandLineAsync(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: NovaEccPro.exe --import <file.csv>");
            return 2;
        }

        var path = args[1];
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"File not found: {path}");
            return 2;
        }

        var settingsStore = SettingsStore.Load();

        using var loggerFactory = LoggerFactory.Create(logging =>
        {
            logging.AddSimpleConsole(options => options.SingleLine = true);
            logging.SetMinimumLevel(LogLevel.Information);
        });

        var database = new Database(settingsStore, loggerFactory.CreateLogger<Database>());

        var init = await database.EnsureCreatedAsync();
        Console.WriteLine(init.Message);
        if (!init.Ok) return 1;

        var text = await File.ReadAllTextAsync(path);
        var (rows, invalid) = ContactsCsv.Parse(text);

        if (rows.Count == 0)
        {
            Console.Error.WriteLine("No usable rows found. Expected two columns: Number,Name");
            return 1;
        }

        var report = await database.ImportAsync(rows);
        Console.WriteLine(report.Message);
        if (invalid > 0) Console.WriteLine($"Skipped {invalid} malformed line(s).");

        return 0;
    }
}
