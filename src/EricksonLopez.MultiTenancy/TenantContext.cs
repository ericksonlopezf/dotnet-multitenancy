// Copyright © Erickson Lopez. MIT License.
namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides factory methods and static instances for <see cref="ITenantContext"/>.
/// </summary>
public static class TenantContext
{
    /// <summary>
    /// Creates a new <see cref="ITenantContext"/> instance with the specified tenant metadata and resolution source.
    /// </summary>
    /// <param name="tenant">The tenant metadata, or <see langword="null"/> if unassigned.</param>
    /// <param name="source">The mechanism through which the tenant was resolved.</param>
    /// <returns>A new immutable <see cref="ITenantContext"/> instance.</returns>
    public static ITenantContext Create(ITenantInfo? tenant, TenantResolutionSource source = TenantResolutionSource.None)
        => new TenantContext<ITenantInfo>(tenant, source);

    /// <summary>
    /// Represents an empty <see cref="ITenantContext"/> instance with no resolved tenant.
    /// </summary>
    public static readonly ITenantContext Empty = new TenantContext<ITenantInfo>(null, TenantResolutionSource.None);
}
