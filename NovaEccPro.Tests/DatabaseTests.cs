using Xunit;
using Moq;
using NovaEccPro;
using NovaEccPro.Data;
using Microsoft.Extensions.Logging;
using System.Threading;
using System.Threading.Tasks;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies that Database.LookupAsync returns SQL errors when queries fail.
/// </summary>
public class DatabaseTests
{
    [Fact]
    public async Task LookupAsync_EmptyQuery_ReturnsError()
    {
        // Arrange
        var settings = new AppSettings
        {
            Sql = new SqlSettings { Server = "localhost", Database = "PhoneBook" },
            Lookup = new LookupSettings { Query = string.Empty }
        };

        var settingsStore = new SettingsStore(settings);
        var logger = Mock.Of<ILogger<Database>>();
        var database = new Database(settingsStore, logger);

        // Act
        var result = await database.LookupAsync("200", CancellationToken.None);

        // Assert - should return error about query not configured
        Assert.NotNull(result.Error);
        Assert.Contains("The lookup query is not configured", result.Error);
    }

    [Fact]
    public async Task LookupAsync_NullQuery_ReturnsError()
    {
        // Arrange
        var settings = new AppSettings
        {
            Sql = new SqlSettings { Server = "localhost", Database = "PhoneBook" },
            Lookup = new LookupSettings { Query = null }
        };

        var settingsStore = new SettingsStore(settings);
        var logger = Mock.Of<ILogger<Database>>();
        var database = new Database(settingsStore, logger);

        // Act
        var result = await database.LookupAsync("200", CancellationToken.None);

        // Assert - should return error about query not configured
        Assert.NotNull(result.Error);
        Assert.Contains("The lookup query is not configured", result.Error);
    }

    [Fact]
    public async Task LookupAsync_QueryWithoutNumberParameter_ReturnsError()
    {
        // Arrange
        var settings = new AppSettings
        {
            Sql = new SqlSettings { Server = "localhost", Database = "PhoneBook" },
            Lookup = new LookupSettings { Query = "SELECT PhoneName FROM dbo.PhoneBook" }
        };

        var settingsStore = new SettingsStore(settings);
        var logger = Mock.Of<ILogger<Database>>();
        var database = new Database(settingsStore, logger);

        // Act
        var result = await database.LookupAsync("200", CancellationToken.None);

        // Assert - should return error about @number parameter
        Assert.NotNull(result.Error);
        Assert.Contains("The lookup query must contain the @number parameter", result.Error);
    }

    [Fact]
    public async Task LookupAsync_ConnectionFailure_ReturnsErrorTuple()
    {
        // Arrange - nothing listens on port 1, so opening the connection fails.
        var settings = new AppSettings
        {
            Sql = new SqlSettings
            {
                Server = "127.0.0.1,1",
                Database = "PhoneBook",
                IntegratedSecurity = true,
                ConnectTimeoutSeconds = 1
            },
            Lookup = new LookupSettings { Query = "SELECT TOP (1) PhoneName FROM dbo.PhoneBook WHERE CallerNumber = @number" }
        };

        var settingsStore = new SettingsStore(settings);
        var logger = Mock.Of<ILogger<Database>>();
        var database = new Database(settingsStore, logger);

        // Act - a failed connection must surface as an error, not an exception.
        var result = await database.LookupAsync("200", CancellationToken.None);

        // Assert
        Assert.Null(result.Name);
        Assert.NotNull(result.Error);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }
}