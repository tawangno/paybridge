using Gateway.Integration;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Providers.MockPayB;
using Microsoft.AspNetCore.Authentication;
using Microsoft.OpenApi;
using Platform.Api.Auth;
using Platform.Api.Callbacks;
using Platform.Api.Dev;
using Platform.Api.Payments;
using Platform.Api.RateLimiting;
using Platform.Api.Support;
using Platform.Core;
using Platform.Core.Observability;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

const string ServiceName = "paybridge-api";
builder.Services.AddPlatformLogging(builder.Configuration, ServiceName, builder.Environment.IsDevelopment());
builder.Services.AddPlatformCore(builder.Configuration);
builder.Services.AddPlatformObservability(builder.Configuration, ServiceName);
builder.Services.AddGatewayIntegration(o => builder.Configuration.GetSection("GatewayIntegration").Bind(o));
builder.Services.AddProviderMetrics<MockPayAApiClient>(MockPayAApiClient.ProviderName);
builder.Services.AddProviderMetrics<MockPayBApiClient>(MockPayBApiClient.ProviderName);
builder.Services.AddTenantRateLimiting(builder.Configuration);
builder.Services.AddHostedService<Platform.Core.Cache.CacheWarmupService>();

builder.Services.AddOptions<ApiOptions>()
    .Bind(builder.Configuration.GetSection("Api"))
    .Validate(o => o.PublicBaseUrl is { IsAbsoluteUri: true }, "Api:PublicBaseUrl must be an absolute URL.")
    .ValidateOnStart();
builder.Services.Configure<DevSeedOptions>(builder.Configuration.GetSection("DevSeed"));

builder.Services.AddAuthentication(ApiKeyDefaults.Scheme)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyDefaults.Scheme, null)
    .AddScheme<AuthenticationSchemeOptions, SupportKeyAuthenticationHandler>(SupportKeyDefaults.Scheme, null);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(SupportKeyDefaults.Policy, p => p
        .AddAuthenticationSchemes(SupportKeyDefaults.Scheme)
        .RequireClaim(SupportKeyDefaults.KeyTypeClaim, SupportKeyDefaults.KeyType));
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<TransactionCreator>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.AddSecurityDefinition(ApiKeyDefaults.Scheme, new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = ApiKeyDefaults.HeaderName,
    });
    o.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference(ApiKeyDefaults.Scheme, document)] = [],
    });
});

var app = builder.Build();

app.UseCorrelationId();
app.UseSerilogRequestLogging(o => o.GetLevel = RequestLogLevel.For);
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await app.Services.MigrateDatabaseAsync();
}

if (app.Environment.IsDevelopment())
{
    await DevSeeder.SeedAsync(
        app.Services,
        app.Configuration.GetSection("DevSeed").Get<DevSeedOptions>() ?? new DevSeedOptions(),
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DevSeeder"));
}

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapTransactionEndpoints();
app.MapCallbackEndpoints();
app.MapSupportEndpoints();
app.MapPlatformHealthChecks();
if (app.Environment.IsDevelopment())
{
    // Side effects (creates payments): never mapped outside Development.
    app.MapDevTestEndpoints();
}

app.Run();

/// <summary>Exposes the entry point type to <c>WebApplicationFactory</c> in integration tests.</summary>
public partial class Program;
