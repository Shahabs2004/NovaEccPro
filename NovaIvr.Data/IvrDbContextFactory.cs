using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace NovaIvr.Data;

/// <summary>
/// Used only by <c>dotnet ef migrations</c>. The values are placeholders: migrations do not connect
/// to a server, and this string is never used at run time.
/// </summary>
public sealed class IvrDbContextFactory : IDesignTimeDbContextFactory<IvrDbContext>
{
    public IvrDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<IvrDbContext>()
            .UseSqlServer("Server=design-time;Database=NovaIvrDesign;User Id=design;Password=design;TrustServerCertificate=true")
            .Options;

        return new IvrDbContext(options);
    }
}
