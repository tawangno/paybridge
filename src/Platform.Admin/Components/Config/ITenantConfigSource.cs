using Microsoft.AspNetCore.Components.Authorization;
using Platform.Admin.Security;
using Platform.Admin.Services;

namespace Platform.Admin.Components.Config;

/// <summary>What the config editor needs; lets the component be tested without a database.</summary>
public interface ITenantConfigSource
{
    IReadOnlyList<string> Providers { get; }

    Task<bool> CanEditAsync();

    Task<IReadOnlyList<TenantRow>> ListAsync();

    Task<TenantConfigView?> LoadAsync(Guid tenantId);

    Task SaveAsync(Guid tenantId, TenantConfigEdit edit);
}

/// <summary>Production source: the signed-in user's identity is passed to <see cref="AdminOperations"/>, which re-checks the role.</summary>
public sealed class AdminTenantConfigSource(AdminOperations operations, AuthenticationStateProvider authentication) : ITenantConfigSource
{
    public IReadOnlyList<string> Providers => AdminOperations.ProviderNames;

    public async Task<bool> CanEditAsync() => (await authentication.GetAuthenticationStateAsync()).User.MayOperate();

    public async Task<IReadOnlyList<TenantRow>> ListAsync() =>
        await operations.ListTenantsAsync((await authentication.GetAuthenticationStateAsync()).User);

    public async Task<TenantConfigView?> LoadAsync(Guid tenantId) =>
        await operations.GetConfigAsync((await authentication.GetAuthenticationStateAsync()).User, tenantId);

    public async Task SaveAsync(Guid tenantId, TenantConfigEdit edit) =>
        await operations.SaveConfigAsync((await authentication.GetAuthenticationStateAsync()).User, tenantId, edit);
}
