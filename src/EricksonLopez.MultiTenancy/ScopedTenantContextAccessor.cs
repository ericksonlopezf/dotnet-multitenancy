// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides access to and single-assignment storage for the ambient tenant context within a scoped lifetime.
/// </summary>
public sealed class ScopedTenantContextAccessor : ITenantContextAccessor
{
    private ITenantContext? _context;

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The tenant context has already been set for this scope.</exception>
    public ITenantContext? TenantContext
    {
        get => Volatile.Read(ref _context);
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            if (Interlocked.CompareExchange(ref _context, value, null) is not null)
            {
                throw new InvalidOperationException(
                    "The tenant context has already been set for this scope. " +
                    "ITenantContext is immutable after assignment. " +
                    "Each scope may only have one tenant context.");
            }
        }
    }
}
