// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;

namespace EricksonLopez.MultiTenancy.Jobs;

/// <summary>
/// Identifies a concrete <c>(TenantId, CompanyId)</c> execution unit iterated by <see cref="IMultiTenantJobExecutor"/>.
/// </summary>
/// <remarks>
/// An uninitialized <see langword="default"/>(<see cref="TenantCompanyScope"/>) instance holds
/// <see cref="TenantId.Empty"/> and <see cref="Guid.Empty"/>. Always construct instances via
/// <see cref="TenantCompanyScope(TenantId, Guid)"/>.
/// </remarks>
public readonly struct TenantCompanyScope : IEquatable<TenantCompanyScope>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TenantCompanyScope"/> struct.
    /// </summary>
    /// <param name="tenantId">The non-empty tenant identifier.</param>
    /// <param name="companyId">The non-empty company identifier.</param>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> is <see cref="TenantId.Empty"/> or <paramref name="companyId"/> is <see cref="Guid.Empty"/>.</exception>
    public TenantCompanyScope(TenantId tenantId, Guid companyId)
    {
        if (tenantId.IsEmpty)
        {
            throw new ArgumentException("TenantId cannot be empty.", nameof(tenantId));
        }

        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("CompanyId cannot be empty.", nameof(companyId));
        }

        TenantId = tenantId;
        CompanyId = companyId;
    }

    /// <summary>
    /// Gets the tenant identifier.
    /// </summary>
    public TenantId TenantId { get; }

    /// <summary>
    /// Gets the company identifier.
    /// </summary>
    public Guid CompanyId { get; }

    /// <inheritdoc />
    public bool Equals(TenantCompanyScope other) =>
        TenantId == other.TenantId && CompanyId == other.CompanyId;

    /// <inheritdoc />
    public override bool Equals(object? obj) =>
        obj is TenantCompanyScope other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(TenantId, CompanyId);

    /// <summary>
    /// Determines whether two <see cref="TenantCompanyScope"/> instances are equal.
    /// </summary>
    /// <param name="left">The first <see cref="TenantCompanyScope"/> to compare.</param>
    /// <param name="right">The second <see cref="TenantCompanyScope"/> to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> and <paramref name="right"/> are equal; otherwise, <see langword="false"/>.</returns>
    public static bool operator ==(TenantCompanyScope left, TenantCompanyScope right) => left.Equals(right);

    /// <summary>
    /// Determines whether two <see cref="TenantCompanyScope"/> instances are not equal.
    /// </summary>
    /// <param name="left">The first <see cref="TenantCompanyScope"/> to compare.</param>
    /// <param name="right">The second <see cref="TenantCompanyScope"/> to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> and <paramref name="right"/> are not equal; otherwise, <see langword="false"/>.</returns>
    public static bool operator !=(TenantCompanyScope left, TenantCompanyScope right) => !left.Equals(right);
}
