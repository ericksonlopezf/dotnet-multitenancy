// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides a concrete implementation of <see cref="IPlatformAdminContext"/> representing an authorized platform administration context.
/// </summary>
public sealed class PlatformAdminContext : IPlatformAdminContext
{
    /// <inheritdoc />
    public bool IsPlatformAdmin { get; }

    /// <inheritdoc />
    public string? AuditReason { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="PlatformAdminContext"/> class.
    /// </summary>
    /// <param name="isPlatformAdmin">Indicates whether the administrative bypass is active.</param>
    /// <param name="auditReason">The mandatory audit trail reason when <paramref name="isPlatformAdmin"/> is <see langword="true"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="isPlatformAdmin"/> is <see langword="true"/> and <paramref name="auditReason"/> is <see langword="null"/>, empty, or whitespace.</exception>
    public PlatformAdminContext(bool isPlatformAdmin = true, string? auditReason = null)
    {
        if (isPlatformAdmin && string.IsNullOrWhiteSpace(auditReason))
        {
            throw new ArgumentException(
                "An explicit non-empty audit reason is required when activating platform administrator privileges.",
                nameof(auditReason));
        }

        IsPlatformAdmin = isPlatformAdmin;
        AuditReason = auditReason;
    }

    /// <summary>
    /// Represents the default empty non-administrative platform context.
    /// </summary>
    public static readonly PlatformAdminContext None = new(isPlatformAdmin: false);
}
