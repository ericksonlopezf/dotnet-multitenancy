// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.MultiTenancy.Stores;

/// <summary>
/// Provides configuration options for <see cref="CachedTenantStore{TTenant}"/>.
/// </summary>
public sealed class CachedTenantStoreOptions
{
    /// <summary>
    /// Gets or sets the maximum duration a tenant cache entry remains valid relative to its insertion time.
    /// </summary>
    /// <value>A positive <see cref="TimeSpan"/>. The default value is <c>5 minutes</c>.</value>
    public TimeSpan AbsoluteExpirationRelativeToNow { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets or sets the duration a tenant cache entry remains valid after its last access.
    /// </summary>
    /// <value>A <see cref="TimeSpan"/> enabling sliding expiration, or <see langword="null"/> to disable it. The default value is <see langword="null"/>.</value>
    public TimeSpan? SlidingExpiration { get; set; }

    /// <summary>
    /// Gets or sets the maximum duration a not-found tenant lookup is retained in cache to prevent cache stampedes and DoS attacks.
    /// </summary>
    /// <value>A positive <see cref="TimeSpan"/> when <see cref="EnableNegativeCaching"/> is <see langword="true"/>. The default value is <c>30 seconds</c>.</value>
    public TimeSpan NegativeCacheExpirationRelativeToNow { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets a value indicating whether negative lookup results (<c>NotFound</c>) are cached.
    /// </summary>
    /// <value><see langword="true"/> to cache not-found responses; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool EnableNegativeCaching { get; set; } = true;

    /// <summary>
    /// Gets or sets an optional entry size assigned to cached records when <c>MemoryCacheOptions.SizeLimit</c> is configured on the host.
    /// </summary>
    /// <value>A strictly positive entry size when specified, or <see langword="null"/>. The default value is <see langword="null"/>.</value>
    public long? EntrySize { get; set; }
}
