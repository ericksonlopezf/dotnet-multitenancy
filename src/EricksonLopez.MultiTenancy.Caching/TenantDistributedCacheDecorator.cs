// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.Caching.Distributed;

namespace EricksonLopez.MultiTenancy.Caching;

/// <summary>
/// Decorates an underlying <see cref="IDistributedCache"/> to automatically partition cache keys by tenant identifier.
/// Enforces fail-closed multi-tenant data isolation by prepending <c>t:{tenantId:N}:</c> to all cache keys.
/// </summary>
public sealed class TenantDistributedCacheDecorator : IDistributedCache
{
    private readonly IDistributedCache _innerCache;
    private readonly ITenantContextAccessor _tenantContextAccessor;

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantDistributedCacheDecorator"/> class.
    /// </summary>
    /// <param name="innerCache">The underlying distributed cache implementation.</param>
    /// <param name="tenantContextAccessor">The accessor used to resolve the ambient tenant context.</param>
    /// <exception cref="ArgumentNullException"><paramref name="innerCache"/> or <paramref name="tenantContextAccessor"/> is <see langword="null"/>.</exception>
    public TenantDistributedCacheDecorator(IDistributedCache innerCache, ITenantContextAccessor tenantContextAccessor)
    {
        _innerCache = innerCache ?? throw new ArgumentNullException(nameof(innerCache));
        _tenantContextAccessor = tenantContextAccessor ?? throw new ArgumentNullException(nameof(tenantContextAccessor));
    }

    /// <summary>
    /// Retrieves the cached byte array for the tenant-partitioned key, or <see langword="null"/> if absent.
    /// </summary>
    /// <param name="key">The unprefixed cache key.</param>
    /// <returns>The cached byte array if present; otherwise, <see langword="null"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="TenantNotFoundException">No active or resolved tenant context exists.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is marked as inactive.</exception>
    public byte[]? Get(string key)
    {
        return _innerCache.Get(PrefixKey(key));
    }

    /// <summary>
    /// Asynchronously retrieves the cached byte array for the tenant-partitioned key, or <see langword="null"/> if absent.
    /// </summary>
    /// <param name="key">The unprefixed cache key.</param>
    /// <param name="token">A token to monitor for cancellation requests during the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the cached byte array if present; otherwise, <see langword="null"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="TenantNotFoundException">No active or resolved tenant context exists.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is marked as inactive.</exception>
    public Task<byte[]?> GetAsync(string key, CancellationToken token = default)
    {
        return _innerCache.GetAsync(PrefixKey(key), token);
    }

    /// <summary>
    /// Stores a byte array in the distributed cache under the tenant-partitioned key.
    /// </summary>
    /// <param name="key">The unprefixed cache key.</param>
    /// <param name="value">The byte array payload to cache.</param>
    /// <param name="options">The expiration options for the cache entry.</param>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No active or resolved tenant context exists.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is marked as inactive.</exception>
    public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        _innerCache.Set(PrefixKey(key), value, options);
    }

    /// <summary>
    /// Asynchronously stores a byte array in the distributed cache under the tenant-partitioned key.
    /// </summary>
    /// <param name="key">The unprefixed cache key.</param>
    /// <param name="value">The byte array payload to cache.</param>
    /// <param name="options">The expiration options for the cache entry.</param>
    /// <param name="token">A token to monitor for cancellation requests during the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous cache write operation.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No active or resolved tenant context exists.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is marked as inactive.</exception>
    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        return _innerCache.SetAsync(PrefixKey(key), value, options, token);
    }

    /// <summary>
    /// Refreshes the sliding expiration window of the tenant-partitioned cache entry, if present.
    /// </summary>
    /// <param name="key">The unprefixed cache key.</param>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="TenantNotFoundException">No active or resolved tenant context exists.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is marked as inactive.</exception>
    public void Refresh(string key)
    {
        _innerCache.Refresh(PrefixKey(key));
    }

    /// <summary>
    /// Asynchronously refreshes the sliding expiration window of the tenant-partitioned cache entry, if present.
    /// </summary>
    /// <param name="key">The unprefixed cache key.</param>
    /// <param name="token">A token to monitor for cancellation requests during the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous refresh operation.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="TenantNotFoundException">No active or resolved tenant context exists.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is marked as inactive.</exception>
    public Task RefreshAsync(string key, CancellationToken token = default)
    {
        return _innerCache.RefreshAsync(PrefixKey(key), token);
    }

    /// <summary>
    /// Removes the tenant-partitioned entry from the distributed cache.
    /// </summary>
    /// <param name="key">The unprefixed cache key.</param>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="TenantNotFoundException">No active or resolved tenant context exists.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is marked as inactive.</exception>
    public void Remove(string key)
    {
        _innerCache.Remove(PrefixKey(key));
    }

    /// <summary>
    /// Asynchronously removes the tenant-partitioned entry from the distributed cache.
    /// </summary>
    /// <param name="key">The unprefixed cache key.</param>
    /// <param name="token">A token to monitor for cancellation requests during the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous removal operation.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="TenantNotFoundException">No active or resolved tenant context exists.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is marked as inactive.</exception>
    public Task RemoveAsync(string key, CancellationToken token = default)
    {
        return _innerCache.RemoveAsync(PrefixKey(key), token);
    }

    private string PrefixKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var context = _tenantContextAccessor.TenantContext
            ?? throw new TenantNotFoundException("Cannot perform multi-tenant cache operations outside an active tenant context.");

        var tenant = context.RequiredTenant;
        return $"t:{tenant.Id.Value:N}:{key}";
    }
}
