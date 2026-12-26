// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.MultiTenancy.AspNetCore.Options;

/// <summary>
/// Provides configuration options for <see cref="TenantOptionsCache{TOptions, TTenant}"/>.
/// </summary>
public sealed class TenantOptionsCacheOptions
{
    /// <summary>
    /// Gets or sets the maximum number of cached tenant options instances before LRU eviction triggers.
    /// </summary>
    /// <value>A positive integer limiting cached entries; non-positive values fall back to <c>10000</c>. The default value is <c>10000</c>.</value>
    public int MaxCapacity { get; set; } = 10000;

    /// <summary>
    /// Gets or sets a value indicating whether to throw <see cref="TenantNotFoundException"/>
    /// when resolving options for an un-scoped or un-resolved tenant context instead of
    /// falling back to a shared global options cache key.
    /// </summary>
    /// <value><see langword="true"/> to throw when no tenant is resolved; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool ThrowOnMissingTenant { get; set; }
}
