// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.AspNetCore.Options;

/// <summary>
/// Provides a tenant-aware options cache that isolates options instances per tenant.
/// </summary>
/// <typeparam name="TOptions">The type of options being cached.</typeparam>
/// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
[SuppressMessage("Major Code Smell", "S2326:Unused type parameters should be removed", Justification = "TTenant generic type parameter is required to distinguish DI registrations per tenant model.")]
public sealed class TenantOptionsCache<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TOptions, TTenant> : IOptionsMonitorCache<TOptions>
    where TOptions : class
    where TTenant : class, ITenantInfo
{
    private const int _defaultMaxCapacity = 10000;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly OptionsCache<TOptions> _innerCache;
    private readonly Lock _lruLock = new();
    private readonly LinkedList<string> _lruList = new();
    private readonly Dictionary<string, LinkedListNode<string>> _lruIndex = new(StringComparer.Ordinal);
    private readonly int _maxCapacity;
    private readonly bool _throwOnMissingTenant;
    private long _clearVersion;

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantOptionsCache{TOptions, TTenant}"/> class.
    /// </summary>
    /// <param name="httpContextAccessor">The HTTP context accessor used to resolve the current tenant.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpContextAccessor"/> is <see langword="null"/>.</exception>
    public TenantOptionsCache(IHttpContextAccessor httpContextAccessor)
        : this(httpContextAccessor, _defaultMaxCapacity, false)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantOptionsCache{TOptions, TTenant}"/> class with explicit capacity and strictness.
    /// </summary>
    /// <param name="httpContextAccessor">The HTTP context accessor used to resolve the current tenant.</param>
    /// <param name="maxCapacity">The maximum number of tenant option instances retained before LRU eviction.</param>
    /// <param name="throwOnMissingTenant">Whether to throw <see cref="TenantNotFoundException"/> when tenant context is missing.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpContextAccessor"/> is <see langword="null"/>.</exception>
    public TenantOptionsCache(
        IHttpContextAccessor httpContextAccessor,
        int maxCapacity,
        bool throwOnMissingTenant = false)
    {
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _maxCapacity = maxCapacity > 0 ? maxCapacity : _defaultMaxCapacity;
        _throwOnMissingTenant = throwOnMissingTenant;
        _innerCache = new OptionsCache<TOptions>();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantOptionsCache{TOptions, TTenant}"/> class with options.
    /// </summary>
    /// <param name="httpContextAccessor">The HTTP context accessor used to resolve the current tenant.</param>
    /// <param name="options">Configuration options for capacity and strict resolution mode.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpContextAccessor"/> is <see langword="null"/>.</exception>
    [ActivatorUtilitiesConstructor]
    public TenantOptionsCache(
        IHttpContextAccessor httpContextAccessor,
        IOptions<TenantOptionsCacheOptions> options)
        : this(
            httpContextAccessor,
            options?.Value?.MaxCapacity ?? _defaultMaxCapacity,
            options?.Value?.ThrowOnMissingTenant ?? false)
    {
    }

    private string GetTenantKey(string? name)
    {
        name ??= Microsoft.Extensions.Options.Options.DefaultName;

        var tenantContext = _httpContextAccessor.HttpContext?.RequestServices?.GetService<ITenantContextAccessor>()?.TenantContext
            ?? AmbientTenantContextHolder.Current;

        if (tenantContext is { IsResolved: true })
        {
            return FormatTenantCacheKey(tenantContext.RequiredTenant.Id.Value, name);
        }

        if (_throwOnMissingTenant)
        {
            throw new TenantNotFoundException("No tenant context is currently resolved and strict tenant resolution is enabled for tenant options.");
        }

        return string.Create(CultureInfo.InvariantCulture, stackalloc char[64], $"global_{name}");
    }

    private static string FormatTenantCacheKey(Guid tenantGuid, string name) =>
        string.Create(CultureInfo.InvariantCulture, stackalloc char[128], $"tenant_{tenantGuid:N}_{name}");

    private void RecordAccess(string key, long observedClearVersion)
    {
        lock (_lruLock)
        {
            if (_clearVersion != observedClearVersion)
            {
                return;
            }

            if (_lruIndex.TryGetValue(key, out var existingNode))
            {
                if (existingNode.Previous is not null && existingNode.List is not null)
                {
                    _lruList.Remove(existingNode);
                    _lruList.AddFirst(existingNode);
                }
            }
            else
            {
                while (_lruList.Count >= _maxCapacity && _lruList.Last is not null)
                {
                    var oldest = _lruList.Last.Value;
                    _lruList.RemoveLast();
                    _lruIndex.Remove(oldest);
                    _innerCache.TryRemove(oldest);
                }

                var newNode = new LinkedListNode<string>(key);
                _lruList.AddFirst(newNode);
                _lruIndex[key] = newNode;
            }
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        lock (_lruLock)
        {
            _clearVersion++;
            _lruList.Clear();
            _lruIndex.Clear();
            _innerCache.Clear();
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="createOptions"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant context is resolved and strict missing-tenant enforcement is enabled.</exception>
    public TOptions GetOrAdd(string? name, Func<TOptions> createOptions)
    {
        ArgumentNullException.ThrowIfNull(createOptions);
        var key = GetTenantKey(name);
        var versionBefore = Volatile.Read(ref _clearVersion);
        var options = _innerCache.GetOrAdd(key, createOptions);
        RecordAccess(key, versionBefore);
        return options;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant context is resolved and strict missing-tenant enforcement is enabled.</exception>
    public bool TryAdd(string? name, TOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var key = GetTenantKey(name);
        var versionBefore = Volatile.Read(ref _clearVersion);
        var added = _innerCache.TryAdd(key, options);
        if (added)
        {
            RecordAccess(key, versionBefore);
        }

        return added;
    }

    /// <inheritdoc />
    /// <exception cref="TenantNotFoundException">No tenant context is resolved and strict missing-tenant enforcement is enabled.</exception>
    public bool TryRemove(string? name)
    {
        var key = GetTenantKey(name);
        return RemoveByKey(key);
    }

    /// <summary>
    /// Attempts to remove a cached options instance for an explicit <see cref="TenantId"/> and optional options name,
    /// enabling administrative or webhook cache invalidation outside an active tenant HTTP context.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant whose cached options should be removed.</param>
    /// <param name="name">The options name, or <see langword="null"/> for the default unnamed options entry.</param>
    /// <returns><see langword="true"/> if the cached options entry was found and removed; otherwise, <see langword="false"/>.</returns>
    public bool TryRemove(TenantId tenantId, string? name = null)
    {
        if (tenantId.IsEmpty)
        {
            return false;
        }

        name ??= Microsoft.Extensions.Options.Options.DefaultName;
        var key = FormatTenantCacheKey(tenantId.Value, name);
        return RemoveByKey(key);
    }

    private bool RemoveByKey(string key)
    {
        lock (_lruLock)
        {
            var removed = _innerCache.TryRemove(key);
            if (_lruIndex.Remove(key, out var node) && node.List is not null)
            {
                _lruList.Remove(node);
            }

            return removed;
        }
    }
}
