extern alias AdminHost;

using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Platform.Api.IntegrationTests.Api;

/// <summary>Browser hardening and health endpoints of the Admin host (Phase 8).</summary>
[Collection(ApiCollection.Name)]
public sealed class AdminSecurityTests(ApiTestEnvironment env)
{
    [Fact]
    public async Task Pages_carry_security_headers()
    {
        using var client = Admin().CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync(new Uri("/account/login", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var headers = response.Headers;
        headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        headers.GetValues("X-Frame-Options").Should().Equal("DENY");
        headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        var csp = headers.GetValues("Content-Security-Policy").Single();
        csp.Should().Contain("default-src 'self'").And.Contain("frame-ancestors 'none'").And.NotContain("unsafe-eval");
        headers.Contains("X-Correlation-Id").Should().BeTrue();
    }

    [Fact]
    public async Task Health_is_anonymous_while_pages_require_login()
    {
        using var client = Admin().CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative));
        using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));
        using var dashboard = await client.GetAsync(new Uri("/", UriKind.Relative));

        live.StatusCode.Should().Be(HttpStatusCode.OK);
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        dashboard.StatusCode.Should().Be(HttpStatusCode.Redirect);
        dashboard.Headers.Location!.ToString().Should().Contain("/account/login");
    }

    [Theory]
    [InlineData("//evil.example/phish")]
    [InlineData("/\\evil.example")]
    [InlineData("/\u001b/evil.example")]
    [InlineData("https://evil.example/")]
    public async Task The_language_switch_never_redirects_off_site(string returnUrl)
    {
        using var client = Admin().CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync(new Uri("/culture/en?returnUrl=" + Uri.EscapeDataString(returnUrl), UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().Should().Be("/");
    }

    private AdminFactory Admin() => env.Track(new AdminFactory(env.ConnectionString, env.RedisConnectionString));

    private sealed class AdminFactory(string connectionString, string redis) : WebApplicationFactory<AdminHost::Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.UseSetting("Redis:ConnectionString", redis);
        }
    }
}
