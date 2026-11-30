using Gateway.Integration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.OpenApi;
using Platform.Api.Auth;
using Platform.Api.Callbacks;
using Platform.Api.Dev;
using Platform.Api.Payments;
using Platform.Core;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPlatformCore(builder.Configuration);
builder.Services.AddGatewayIntegration(o => builder.Configuration.GetSection("GatewayIntegration").Bind(o));

builder.Services.AddOptions<ApiOptions>()
    .Bind(builder.Configuration.GetSection("Api"))
    .Validate(o => o.PublicBaseUrl is { IsAbsoluteUri: true }, "Api:PublicBaseUrl must be an absolute URL.")
    .ValidateOnStart();
builder.Services.Configure<DevSeedOptions>(builder.Configuration.GetSection("DevSeed"));

builder.Services.AddAuthentication(ApiKeyDefaults.Scheme)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyDefaults.Scheme, null);
builder.Services.AddAuthorization();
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

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapTransactionEndpoints();
app.MapCallbackEndpoints();

app.Run();

/// <summary>Exposes the entry point type to <c>WebApplicationFactory</c> in integration tests.</summary>
public partial class Program;
