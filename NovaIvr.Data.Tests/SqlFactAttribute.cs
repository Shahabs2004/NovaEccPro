namespace NovaIvr.Data.Tests;

/// <summary>A test that needs a disposable SQL Server. Set NOVACDR_TEST_SQL to its connection string.</summary>
public sealed class SqlFactAttribute : FactAttribute
{
    public const string Variable = "NOVACDR_TEST_SQL";

    public SqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"Set {Variable} to a TEST SQL Server connection string.";
        }
    }
}
