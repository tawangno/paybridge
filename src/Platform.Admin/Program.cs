using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Platform.Admin.Components;
using Platform.Admin.Components.Config;
using Platform.Admin.Security;
using Platform.Admin.Services;
using Platform.Core;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPlatformCore(builder.Configuration);

builder.Services.AddDbContext<AdminIdentityDbContext>(o => o.UseNpgsql(
    builder.Configuration.GetConnectionString(Platform.Core.ServiceCollectionExtensions.WriteConnectionName),
    n => n.MigrationsHistoryTable("__EFMigrationsHistory", AdminIdentityDbContext.Schema)));

builder.Services.AddIdentity<IdentityUser, IdentityRole>(o =>
    {
        o.Password.RequiredLength = 12;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.User.RequireUniqueEmail = true;
    })
    .AddEntityFrameworkStores<AdminIdentityDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/account/login";
    o.AccessDeniedPath = "/account/denied";
    o.Cookie.Name = "PayBridge.Admin";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.SlidingExpiration = true;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
});

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AdminRoles.CanView, p => p.RequireRole(AdminRoles.All))
    .AddPolicy(AdminRoles.CanOperate, p => p.RequireRole(AdminRoles.Admin, AdminRoles.Operator))
    .AddPolicy(AdminRoles.CanAdminister, p => p.RequireRole(AdminRoles.Admin));
builder.Services.AddCascadingAuthenticationState();

builder.Services.AddLocalization(o => o.ResourcesPath = "Resources");
builder.Services.Configure<AdminSeedOptions>(builder.Configuration.GetSection("AdminSeed"));
builder.Services.AddScoped<AdminOperations>();
builder.Services.AddScoped<ITenantConfigSource, AdminTenantConfigSource>();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await app.Services.MigrateDatabaseAsync();
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AdminIdentityDbContext>().Database.MigrateAsync();
}

await AdminSeeder.SeedAsync(
    app.Services,
    app.Configuration.GetSection("AdminSeed").Get<AdminSeedOptions>() ?? new AdminSeedOptions(),
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("AdminSeeder"));

string[] cultures = ["th", "en"];
app.UseRequestLocalization(new RequestLocalizationOptions()
    .SetDefaultCulture("th")
    .AddSupportedCultures(cultures)
    .AddSupportedUICultures(cultures));

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.MapPost("/account/logout", async (SignInManager<IdentityUser> signIn) =>
{
    await signIn.SignOutAsync();
    return Results.LocalRedirect("/account/login");
});

app.MapGet("/culture/{culture}", (string culture, string? returnUrl, HttpContext http) =>
{
    if (cultures.Contains(culture, StringComparer.Ordinal))
    {
        http.Response.Cookies.Append(
            CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(CultureInfo.GetCultureInfo(culture))),
            new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), HttpOnly = true, SameSite = SameSiteMode.Lax, IsEssential = true });
    }

    return Results.LocalRedirect(string.IsNullOrEmpty(returnUrl) || !returnUrl.StartsWith('/') ? "/" : returnUrl);
});

app.Run();
