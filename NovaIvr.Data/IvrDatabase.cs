using Microsoft.EntityFrameworkCore;

namespace NovaIvr.Data;

/// <summary>Creates or updates the IVR database. The caller gives the connection string.</summary>
public static class IvrDatabase
{
    /// <summary>Creates the database when it is missing, then applies every pending migration.</summary>
    public static async Task MigrateAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is needed.", nameof(connectionString));
        }

        var options = new DbContextOptionsBuilder<IvrDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        try
        {
            await using var db = new IvrDbContext(options);
            await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex)
        {
            throw new IvrStoreException("The IVR database could not be reached or migrated.", ex);
        }
    }
}
