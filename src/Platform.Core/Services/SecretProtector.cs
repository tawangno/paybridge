using Microsoft.AspNetCore.DataProtection;

namespace Platform.Core.Services;

/// <summary>Encrypts provider secrets at rest with ASP.NET Data Protection (key ring shared via the database).</summary>
public sealed class SecretProtector(IDataProtectionProvider provider)
{
    private const string Purpose = "PayBridge.ProviderAccount.Secret.v1";

    private readonly IDataProtector _protector =
        (provider ?? throw new ArgumentNullException(nameof(provider))).CreateProtector(Purpose);

    public string Protect(string secret) => _protector.Protect(secret);

    public string Unprotect(string protectedSecret) => _protector.Unprotect(protectedSecret);
}
