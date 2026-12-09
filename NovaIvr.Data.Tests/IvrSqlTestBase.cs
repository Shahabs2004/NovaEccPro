using Microsoft.Data.SqlClient;

namespace NovaIvr.Data.Tests;

/// <summary>
/// One random-named test database per test class. It is made by the migrations and dropped afterwards.
/// </summary>
public abstract class IvrSqlTestBase : IAsyncLifetime
{
    private string? _server;
    private string _connection = "";

    protected string DatabaseName { get; private set; } = "";

    protected string ConnectionString => _connection;

    protected IvrStore Store { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _server = Environment.GetEnvironmentVariable(SqlFactAttribute.Variable);
        if (string.IsNullOrWhiteSpace(_server))
        {
            return;
        }

        DatabaseName = "NovaIvrTest_" + Guid.NewGuid().ToString("N");
        _connection = new SqlConnectionStringBuilder(_server) { InitialCatalog = DatabaseName }.ConnectionString;
        await IvrDatabase.MigrateAsync(_connection);
        Store = new IvrStore(_connection);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_server))
        {
            return;
        }

        SqlConnection.ClearAllPools();
        var master = new SqlConnectionStringBuilder(_server) { InitialCatalog = "master" }.ConnectionString;
        // DatabaseName is generated above and always starts with NovaIvrTest_.
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            $"IF DB_ID(N'{DatabaseName}') IS NOT NULL BEGIN ALTER DATABASE [{DatabaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DatabaseName}]; END",
            connection);
        await command.ExecuteNonQueryAsync();
    }
}
