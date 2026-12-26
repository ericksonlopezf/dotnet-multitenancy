// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.Authentication;

/// <summary>
/// Tenant-aware <see cref="IAuthenticationSchemeProvider"/> that dynamically forwards default authentication, challenge,
/// forbid, sign-in, and sign-out scheme resolution per active tenant without relying on startup-cached <see cref="IOptions{TOptions}"/>.
/// </summary>
/// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
internal sealed class TenantAuthenticationSchemeProvider<TTenant> : IAuthenticationSchemeProvider
    where TTenant : class, ITenantInfo
{
    private readonly AuthenticationSchemeProvider _inner;
    private readonly IOptionsMonitor<AuthenticationOptions> _tenantAuthOptionsMonitor;
    private readonly TenantAuthenticationOptions _tenantSchemeOptions;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public TenantAuthenticationSchemeProvider(
        IOptions<AuthenticationOptions> baseOptions,
        IOptionsMonitor<AuthenticationOptions> tenantAuthOptionsMonitor,
        IOptions<TenantAuthenticationOptions> tenantSchemeOptions,
        IHttpContextAccessor httpContextAccessor)
    {
        ArgumentNullException.ThrowIfNull(baseOptions);
        _tenantAuthOptionsMonitor = tenantAuthOptionsMonitor ?? throw new ArgumentNullException(nameof(tenantAuthOptionsMonitor));
        _tenantSchemeOptions = tenantSchemeOptions?.Value ?? new TenantAuthenticationOptions();
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _inner = new AuthenticationSchemeProvider(baseOptions);
    }

    public void AddScheme(AuthenticationScheme scheme) => _inner.AddScheme(scheme);

    public bool TryAddScheme(AuthenticationScheme scheme) => _inner.TryAddScheme(scheme);

    public void RemoveScheme(string name) => _inner.RemoveScheme(name);

    public Task<IEnumerable<AuthenticationScheme>> GetAllSchemesAsync() => _inner.GetAllSchemesAsync();

    public Task<IEnumerable<AuthenticationScheme>> GetRequestHandlerSchemesAsync() => _inner.GetRequestHandlerSchemesAsync();

    public Task<AuthenticationScheme?> GetSchemeAsync(string name) => _inner.GetSchemeAsync(name);

    public Task<AuthenticationScheme?> GetDefaultAuthenticateSchemeAsync() =>
        ResolveTenantSchemeAsync(
            static opts => opts.DefaultAuthenticateScheme ?? opts.DefaultScheme,
            () => _inner.GetDefaultAuthenticateSchemeAsync());

    public Task<AuthenticationScheme?> GetDefaultChallengeSchemeAsync() =>
        ResolveTenantSchemeAsync(
            static opts => opts.DefaultChallengeScheme ?? opts.DefaultScheme,
            () => _inner.GetDefaultChallengeSchemeAsync());

    public Task<AuthenticationScheme?> GetDefaultForbidSchemeAsync() =>
        ResolveTenantSchemeAsync(
            static opts => opts.DefaultForbidScheme ?? opts.DefaultChallengeScheme ?? opts.DefaultScheme,
            () => _inner.GetDefaultForbidSchemeAsync());

    public Task<AuthenticationScheme?> GetDefaultSignInSchemeAsync() =>
        ResolveTenantSchemeAsync(
            static opts => opts.DefaultSignInScheme ?? opts.DefaultScheme,
            () => _inner.GetDefaultSignInSchemeAsync());

    public Task<AuthenticationScheme?> GetDefaultSignOutSchemeAsync() =>
        ResolveTenantSchemeAsync(
            static opts => opts.DefaultSignOutScheme ?? opts.DefaultSignInScheme ?? opts.DefaultScheme,
            () => _inner.GetDefaultSignOutSchemeAsync());

    private Task<AuthenticationScheme?> ResolveTenantSchemeAsync(
        Func<AuthenticationOptions, string?> selectFromOptions,
        Func<Task<AuthenticationScheme?>> fallback)
    {
        var tenantContext = _httpContextAccessor.HttpContext?.RequestServices?.GetService<ITenantContextAccessor>()?.TenantContext
            ?? AmbientTenantContextHolder.Current;

        if (tenantContext?.Tenant is TTenant { IsActive: true } tenant && !tenant.Id.IsEmpty)
        {
            var selectedScheme = _tenantSchemeOptions.DefaultSchemeSelector?.Invoke(tenant);
            if (!string.IsNullOrEmpty(selectedScheme))
            {
                return _inner.GetSchemeAsync(selectedScheme);
            }

            var perTenantOptions = _tenantAuthOptionsMonitor.CurrentValue;
            var configuredScheme = selectFromOptions(perTenantOptions);
            if (!string.IsNullOrEmpty(configuredScheme))
            {
                return _inner.GetSchemeAsync(configuredScheme);
            }
        }

        return fallback();
    }
}
