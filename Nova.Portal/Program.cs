using System.Net;
using Nova.Portal;

// NOVAPORTAL_DATA_DIR lets a test run keep everything away from the real data folder.
var dataFolder = Environment.GetEnvironmentVariable("NOVAPORTAL_DATA_DIR") is { Length: > 0 } custom
    ? custom
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NovaPortal");

var settings = new PortalSettingsStore(dataFolder,
    message => Console.Error.WriteLine("Nova.Portal settings: " + message));

var plan = PortalListenPlan.Plan(settings.Current.ListenAddress, settings.Current.Port,
    settings.Current.CertificateThumbprint, PortalCertificates.HasUsable);

if (plan.Error is not null)
{
    Console.Error.WriteLine("Nova.Portal cannot start: " + plan.Error);
    return 1;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Host.UseWindowsService(o => o.ServiceName = "NovaPortal");

builder.WebHost.ConfigureKestrel(k =>
{
    var address = plan.BindAddress.Length == 0 ? IPAddress.Any : IPAddress.Parse(plan.BindAddress);
    k.Listen(address, plan.Port, listen =>
    {
        listen.Protocols = plan.Protocols;
        if (plan.UseHttps)
        {
            var certificate = PortalCertificates.Load(plan.Thumbprint)
                ?? throw new InvalidOperationException("The certificate could not be loaded.");
            listen.UseHttps(certificate);
        }
    });
});

PortalAuth.AddPortalAuthentication(builder.Services);

var clock = TimeProvider.System;
var services = new PortalServices(
    settings,
    new PortalSessions(clock),
    new PortalAuditService(dataFolder, clock, message => Console.Error.WriteLine("Nova.Portal audit: " + message)),
    clock,
    new NtAccountGroupResolver(),
    new EccKeyStore(dataFolder, log: message => Console.Error.WriteLine("Nova.Portal ecc key: " + message)),
    CdrKeyStore: new CdrKeyStore(dataFolder, log: message => Console.Error.WriteLine("Nova.Portal cdr key: " + message)));

PortalApi.Configure(builder, services);

var app = builder.Build();
if (settings.Problem is not null)
    app.Logger.LogError("Settings problem: {Problem} Bootstrap-only access is used.", settings.Problem);
if (!plan.UseHttps)
    app.Logger.LogWarning("No certificate is configured. The portal listens on loopback over HTTP only.");

PortalApi.Map(app);
try
{
    app.Start();
    app.WaitForShutdown();
    return 0;
}
catch (Exception ex)
{
    if (PortalPortInUse.ReportStartupFailure(ex, app.Logger, Console.Error) is int exitCode)
        return exitCode;
    throw;
}
