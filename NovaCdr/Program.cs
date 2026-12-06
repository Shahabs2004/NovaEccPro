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
var callSource = new SqlCallSource(stores);
// Provide extensions source for the API (name/department filtering)
var extensions = stores.GetExtensionsAsync();

Api.Configure(builder, new AppServices(settings, callSource, extensions, clock));

var app = builder.Build();
Api.Map(app);
app.Run();
