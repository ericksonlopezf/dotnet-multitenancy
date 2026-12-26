// Copyright © Erickson Lopez. MIT License.
using System.Collections.Generic;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides a default in-memory store for retrieving and managing <see cref="TenantInfo"/> metadata.
/// </summary>
public sealed class InMemoryTenantStore : InMemoryTenantStore<TenantInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryTenantStore"/> class.
    /// </summary>
    public InMemoryTenantStore() { }

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryTenantStore"/> class with a maximum capacity limit.
    /// </summary>
    /// <param name="maxCapacity">The maximum capacity limit for stored tenants.</param>
    /// <exception cref="System.ArgumentOutOfRangeException"><paramref name="maxCapacity"/> is less than or equal to zero.</exception>
    public InMemoryTenantStore(int maxCapacity) : base(maxCapacity) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryTenantStore"/> class seeded with the specified tenants.
    /// </summary>
    /// <param name="tenants">The initial collection of tenants.</param>
    /// <exception cref="System.ArgumentNullException"><paramref name="tenants"/> is <see langword="null"/>.</exception>
    /// <exception cref="System.ArgumentException">A tenant has an empty <see cref="TenantId"/>.</exception>
    /// <exception cref="System.InvalidOperationException">Duplicate tenant names exist across distinct tenant identifiers.</exception>
    public InMemoryTenantStore(IEnumerable<TenantInfo> tenants) : base(tenants) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryTenantStore"/> class seeded with the specified tenants and a maximum capacity limit.
    /// </summary>
    /// <param name="tenants">The initial collection of tenants.</param>
    /// <param name="maxCapacity">The maximum capacity limit for stored tenants.</param>
    /// <exception cref="System.ArgumentNullException"><paramref name="tenants"/> is <see langword="null"/>.</exception>
    /// <exception cref="System.ArgumentOutOfRangeException"><paramref name="maxCapacity"/> is less than or equal to zero.</exception>
    /// <exception cref="System.ArgumentException">A tenant has an empty <see cref="TenantId"/>.</exception>
    /// <exception cref="System.InvalidOperationException">The initial tenants exceed <paramref name="maxCapacity"/> or contain duplicate names.</exception>
    public InMemoryTenantStore(IEnumerable<TenantInfo> tenants, int maxCapacity) : base(tenants, maxCapacity) { }
}
