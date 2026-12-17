using Microsoft.EntityFrameworkCore;
using NovaIvr.Data;

namespace NovaIvr.Engine.Tests;

public sealed class MigrationVersionTests
{
    [Fact]
    public void ExpectedMigrationId_IsTheLastMigration()
    {
        var options = new DbContextOptionsBuilder<IvrDbContext>()
            .UseSqlServer("Server=.;Database=NovaIvrNoConnect;Integrated Security=True")
            .Options;

        using var db = new IvrDbContext(options);
        var migrations = db.Database.GetMigrations().ToList();

        Assert.NotEmpty(migrations);
        Assert.Equal(IvrStore.ExpectedMigrationId, migrations.Last());
    }
}
