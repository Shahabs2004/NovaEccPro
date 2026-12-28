using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Nova.Portal.Tests;

public class PortalPortInUseStartupTests
{
    [Fact]
    public void OccupiedPortReportsSingleMessageAndReturnsOneWithoutThrowing()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novaportal-port-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            File.WriteAllText(Path.Combine(folder, "settings.json"),
                JsonSerializer.Serialize(new { Port = port, ListenAddress = "127.0.0.1" }));

            var previousDir = Environment.GetEnvironmentVariable("NOVAPORTAL_DATA_DIR");
            var previousError = Console.Error;
            var error = new StringWriter();
            int? exitCode;
            Exception? thrown = null;
            try
            {
                Environment.SetEnvironmentVariable("NOVAPORTAL_DATA_DIR", folder);
                Console.SetError(error);
                var entry = typeof(PortalPortInUse).Assembly.EntryPoint!;
                exitCode = (int?)entry.Invoke(null, new object[] { Array.Empty<string>() });
            }
            catch (Exception ex)
            {
                thrown = ex;
                exitCode = null;
            }
            finally
            {
                Console.SetError(previousError);
                Environment.SetEnvironmentVariable("NOVAPORTAL_DATA_DIR", previousDir);
            }

            Assert.Null(thrown);
            Assert.Equal(1, exitCode);
            var message = PortalPortInUse.GetMessage(new SocketException(10048));
            Assert.Equal(message, error.ToString().Trim());
        }
        finally
        {
            listener.Stop();
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { /* temp folder */ }
        }
    }
}
