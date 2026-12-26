// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.MultiTenancy.Testing;

/// <summary>
/// Provides an in-memory test double for <see cref="ITenantStore"/> designed for testing without database dependencies.
/// </summary>
public sealed class FakeTenantStore : ITenantStore
{
    private readonly ConcurrentDictionary<TenantId, ITenantInfo> _tenants = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="FakeTenantStore"/> class.
    /// </summary>
    public FakeTenantStore()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="FakeTenantStore"/> class pre-populated with the specified tenants.
    /// </summary>
    /// <param name="tenants">The initial tenants to seed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tenants"/> is <see langword="null"/>.</exception>
    public FakeTenantStore(IEnumerable<ITenantInfo> tenants)
    {
        ArgumentNullException.ThrowIfNull(tenants);
        foreach (var tenant in tenants)
        {
            _tenants[tenant.Id] = tenant;
        }
    }

    /// <summary>
    /// Adds or updates a tenant in the store.
    /// </summary>
    /// <param name="tenant">The tenant to register.</param>
    /// <returns>The current store instance for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tenant"/> is <see langword="null"/>.</exception>
    public FakeTenantStore WithTenant(ITenantInfo tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        _tenants[tenant.Id] = tenant;
        return this;
    }

    /// <summary>
    /// Removes a tenant from the store.
    /// </summary>
    /// <param name="tenantId">The tenant identifier to remove.</param>
    /// <returns><see langword="true"/> if the tenant was successfully removed; otherwise, <see langword="false"/>.</returns>
    public bool RemoveTenant(TenantId tenantId)
    {
        return _tenants.TryRemove(tenantId, out _);
    }

    /// <inheritdoc />
    public Task<Result<ITenantInfo>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_tenants.TryGetValue(tenantId, out var tenant))
        {
            return Task.FromResult(Result<ITenantInfo>.Success(tenant));
        }

        return Task.FromResult(Result<ITenantInfo>.Failure(TenantErrors.NotFound(tenantId)));
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ITenantInfo> GetAllStreamAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var tenant in _tenants.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return tenant;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}
