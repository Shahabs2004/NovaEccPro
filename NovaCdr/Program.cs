using NovaCdr;

// NOVACDR_DATA_DIR lets a test run keep everything away from the real data folder.
var dataFolder = Environment.GetEnvironmentVariable("NOVACDR_DATA_DIR") is { Length: > 0 } custom
    ? custom
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NovaCdr");
var clock = TimeProvider.System;

var settings = new SettingsStore(Path.Combine(dataFolder, "settings.json"), new DpapiProtector());
var port = settings.Current.Port;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Host.UseWindowsService(o => o.ServiceName = "NovaCdr");
builder.WebHost.UseUrls($"http://*:{port}");

var stores = new StoreProvider(settings);
var status = new ImportStatus();
var importer = new ImporterFactory(settings, stores, ImportService.Settle, clock);

var axl = new NovaCdr.Core.Cucm.AxlClient();
var extensions = new SqlExtensionSource(stores);
var directory = new DirectorySync(
    () => AxlApi.Stored(settings), axl.QueryDirectoryAsync, extensions.UpsertAsync, clock);

Api.Configure(builder, new AppServices(
    settings, new SqlCallSource(stores), extensions, status, clock, directory, axl.TestAsync));
builder.Services.AddSingleton(directory);
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<TimeProvider>(clock);
builder.Services.AddHostedService<DirectorySyncService>();
builder.Services.AddSingleton(sp => new ImportRunner(
    importer.ScanAsync, status, clock, sp.GetRequiredService<ILoggerFactory>().CreateLogger("NovaCdr.Import")));
builder.Services.AddHostedService<ImportService>();

var app = builder.Build();
if (!string.IsNullOrEmpty(settings.SuiteDefaultsPath))
    Console.WriteLine($"Defaults from suite.json ({settings.SuiteDefaultsPath})");
Api.Map(app);
app.Run();
