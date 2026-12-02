using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using Platform.Admin.Security;
using Platform.Admin.SupportChat;

namespace Platform.Admin.Tests.SupportChat;

public sealed class StaffTokenIssuerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    private static StaffTokenIssuer Issuer(AiSupportChatOptions? options = null) =>
        new(options ?? ChatTest.Options(), new FakeTimeProvider(Now));

    /// <summary>Checks the token the way AiSupportChat does: HMAC-SHA256 over the first part, base64url without padding.</summary>
    private static JsonElement Verify(string token, string secret = ChatTest.Secret)
    {
        var parts = token.Split('.');
        parts.Should().HaveCount(2);
        parts.Should().OnlyContain(p => p.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'), "base64url without padding");
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes(parts[0]));
        Decode(parts[1]).Should().Equal(expected);
        return JsonDocument.Parse(Decode(parts[0])).RootElement.Clone();
    }

    private static byte[] Decode(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded + new string('=', (4 - (padded.Length % 4)) % 4));
    }

    [Fact]
    public void Carries_the_signed_in_staff_member_the_tenant_and_a_five_minute_lifetime()
    {
        var tenant = Guid.NewGuid();

        var claims = Verify(Issuer().Issue(ChatTest.User(AdminRoles.Operator, "id-42"), tenant));

        claims.GetProperty("sub").GetString().Should().Be("id-42");
        claims.GetProperty("name").GetString().Should().Be("operator@test");
        claims.GetProperty("role").GetString().Should().Be("Operator");
        claims.GetProperty("tenant").GetString().Should().Be(tenant.ToString());
        claims.GetProperty("iat").GetInt64().Should().Be(Now.ToUnixTimeSeconds());
        claims.GetProperty("exp").GetInt64().Should().Be(Now.ToUnixTimeSeconds() + 300);
        claims.GetProperty("jti").GetString().Should().MatchRegex("^[0-9a-f]{32}$");
    }

    [Fact]
    public void Every_token_has_a_new_jti_and_no_tenant_claim_when_none_is_given()
    {
        var issuer = Issuer();
        var user = ChatTest.User(AdminRoles.Viewer);

        var first = Verify(issuer.Issue(user, null));
        var second = Verify(issuer.Issue(user, null));

        first.TryGetProperty("tenant", out _).Should().BeFalse();
        first.GetProperty("jti").GetString().Should().NotBe(second.GetProperty("jti").GetString());
        first.GetProperty("role").GetString().Should().Be("Viewer");
    }

    [Fact]
    public void The_highest_role_wins_and_a_different_secret_does_not_verify()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "both@test"), new Claim(ClaimTypes.Role, AdminRoles.Viewer), new Claim(ClaimTypes.Role, AdminRoles.Admin)], "test"));
        var token = Issuer().Issue(user, null);

        Verify(token).GetProperty("role").GetString().Should().Be("Admin");
        Verify(token).GetProperty("sub").GetString().Should().Be("both@test", "the user name is the id when there is no id claim");
        var act = () => Verify(token, "another-secret-that-is-long-enough-0123456789");
        act.Should().Throw<Exception>();
    }

    [Fact]
    public void Refuses_users_without_a_console_role_and_an_unconfigured_secret()
    {
        var anonymous = () => Issuer().Issue(ChatTest.User(null), null);
        var noRole = () => Issuer().Issue(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "x")], "test")), null);
        var shortSecret = () => Issuer(new AiSupportChatOptions { BaseUrl = new Uri("http://x/"), StaffTokenSecret = "too-short" })
            .Issue(ChatTest.User(AdminRoles.Admin), null);

        anonymous.Should().Throw<UnauthorizedAccessException>();
        noRole.Should().Throw<UnauthorizedAccessException>();
        shortSecret.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Empty_settings_from_the_environment_bind_to_not_configured()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AiSupportChat:BaseUrl"] = "",
                ["AiSupportChat:PublicUrl"] = "",
                ["AiSupportChat:StaffTokenSecret"] = "",
            })
            .Build();

        var options = configuration.GetSection(AiSupportChatOptions.SectionName).Get<AiSupportChatOptions>();

        (options ?? new AiSupportChatOptions()).IsConfigured.Should().BeFalse();

        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AiSupportChat:BaseUrl"] = "http://localhost:5090/",
                ["AiSupportChat:StaffTokenSecret"] = ChatTest.Secret,
            })
            .Build()
            .GetSection(AiSupportChatOptions.SectionName).Get<AiSupportChatOptions>();

        configured!.IsConfigured.Should().BeTrue();
    }

    [Fact]
    public void Options_never_print_the_secret()
    {
        ChatTest.Options().ToString().Should().NotContain(ChatTest.Secret);
        ChatTest.Options().IsConfigured.Should().BeTrue();
        new AiSupportChatOptions { BaseUrl = new Uri("http://x/") }.IsConfigured.Should().BeFalse();
    }
}
