using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Platform.Admin.Components;
using Platform.Admin.Components.Config;
using Platform.Admin.Security;
using Platform.Admin.Services;
using Platform.Admin.SupportChat;
using Platform.Core;
using Platform.Core.Observability;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

const string ServiceName = "paybridge-admin";
builder.Services.AddPlatformLogging(builder.Configuration, ServiceName, builder.Environment.IsDevelopment());
builder.Services.AddPlatformCore(builder.Configuration);
builder.Services.AddPlatformObservability(builder.Configuration, ServiceName);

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

// AiSupportChat: URL and staff-token secret from user-secrets / environment. Called only from this server.
var chatOptions = builder.Configuration.GetSection(AiSupportChatOptions.SectionName).Get<AiSupportChatOptions>() ?? new AiSupportChatOptions();
builder.Services.AddSingleton(chatOptions);
builder.Services.AddSingleton<StaffTokenIssuer>();
builder.Services.AddHttpClient<AiSupportChatClient>(AiSupportChatClient.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddScoped<IBotSettings, BotSettingsOperations>();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();

app.Logger.LogInformation("AiSupportChat {State} ({BaseUrl}).", chatOptions.IsConfigured ? "configured" : "not configured: the chat window and bot settings page are off",
    chatOptions.BaseUrl);

app.UseCorrelationId();
app.UseSerilogRequestLogging(o => o.GetLevel = RequestLogLevel.For);
app.UseSecurityHeaders();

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
app.MapPlatformHealthChecks();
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

    // Only same-site paths: "//host" and "/\host" are protocol-relative and would leave the site.
    return Results.LocalRedirect(IsLocalPath(returnUrl) ? returnUrl! : "/");
});

app.Run();

static bool IsLocalPath(string? url) =>
    !string.IsNullOrEmpty(url) && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\')) && !url.Any(char.IsControl);
