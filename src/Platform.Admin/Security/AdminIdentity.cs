using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Platform.Admin.Security;

/// <summary>ASP.NET Identity store for admin users, in its own <c>identity</c> schema and migration history.</summary>
public sealed class AdminIdentityDbContext(DbContextOptions<AdminIdentityDbContext> options) : IdentityDbContext<IdentityUser>(options)
{
    public const string Schema = "identity";

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(Schema);
    }
}

/// <summary>Used only by <c>dotnet ef</c>; adding a migration needs no running database.</summary>
public sealed class AdminIdentityDesignTimeFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<AdminIdentityDbContext>
{
    public AdminIdentityDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AdminIdentityDbContext>()
            .UseNpgsql(
                Environment.GetEnvironmentVariable("PAYBRIDGE_DESIGN_CONNECTION") ?? "Host=localhost;Database=paybridge;Username=paybridge",
                n => n.MigrationsHistoryTable("__EFMigrationsHistory", AdminIdentityDbContext.Schema))
            .Options);
}

/// <summary>Seed values from environment / user-secrets (never appsettings).</summary>
public sealed class AdminSeedOptions
{
    public string? Email { get; set; }

    public string? Password { get; set; }
}

public static partial class AdminSeeder
{
    /// <summary>Ensures the three roles exist and, when configured, an Admin user.</summary>
    public static async Task SeedAsync(IServiceProvider services, AdminSeedOptions options, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        using var scope = services.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in AdminRoles.All)
        {
            if (!await roles.RoleExistsAsync(role))
            {
                await roles.CreateAsync(new IdentityRole(role));
            }
        }

        if (string.IsNullOrWhiteSpace(options.Email) || string.IsNullOrEmpty(options.Password))
        {
            LogNoSeed(logger);
            return;
        }

        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = await users.FindByEmailAsync(options.Email);
        if (user is null)
        {
            user = new IdentityUser { UserName = options.Email, Email = options.Email, EmailConfirmed = true };
            var created = await users.CreateAsync(user, options.Password);
            if (!created.Succeeded)
            {
                throw new InvalidOperationException("Seed admin could not be created: " + string.Join("; ", created.Errors.Select(e => e.Description)));
            }
        }

        if (!await users.IsInRoleAsync(user, AdminRoles.Admin))
        {
            await users.AddToRoleAsync(user, AdminRoles.Admin);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "No AdminSeed:Email/Password configured; no admin user seeded.")]
    private static partial void LogNoSeed(ILogger logger);
}
