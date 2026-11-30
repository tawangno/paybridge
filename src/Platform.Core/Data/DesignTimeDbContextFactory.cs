using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Platform.Core.Data;

/// <summary>
/// Used only by <c>dotnet ef</c>. Reads <c>PAYBRIDGE_DESIGN_CONNECTION</c>; adding a migration needs no
/// running database, so a placeholder is used when the variable is absent.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("PAYBRIDGE_DESIGN_CONNECTION")
            ?? "Host=localhost;Database=paybridge;Username=paybridge";
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
        return new AppDbContext(options);
    }
}
