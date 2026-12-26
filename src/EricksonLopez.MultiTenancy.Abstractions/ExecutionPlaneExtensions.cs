// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides wire-format serialization and zero-allocation parsing helpers for <see cref="ExecutionPlane"/>.
/// </summary>
public static class ExecutionPlaneExtensions
{
    /// <summary>
    /// Converts an <see cref="ExecutionPlane"/> value to its canonical uppercase wire code.
    /// </summary>
    /// <param name="plane">The execution plane value.</param>
    /// <returns>The canonical wire code (<c>CONTROL</c>, <c>TENANT</c>, <c>M2M</c>, <c>BOOTSTRAP</c>), or an empty string for <see cref="ExecutionPlane.Unspecified"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="plane"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    public static string ToWireCode(this ExecutionPlane plane) => plane switch
    {
        ExecutionPlane.Unspecified => string.Empty,
        ExecutionPlane.Control => "CONTROL",
        ExecutionPlane.Tenant => "TENANT",
        ExecutionPlane.M2M => "M2M",
        ExecutionPlane.Bootstrap => "BOOTSTRAP",
        _ => throw new ArgumentOutOfRangeException(nameof(plane), plane, "Unsupported execution plane value.")
    };

    /// <summary>
    /// Attempts to parse a wire code string into an <see cref="ExecutionPlane"/> value.
    /// </summary>
    /// <param name="value">The raw wire code string (case-insensitive).</param>
    /// <param name="plane">When this method returns, contains the parsed <see cref="ExecutionPlane"/> if successful; otherwise, <see cref="ExecutionPlane.Unspecified"/>.</param>
    /// <returns><see langword="true"/> if a non-empty wire code was recognized; otherwise, <see langword="false"/>.</returns>
    public static bool TryParseWireCode(string? value, out ExecutionPlane plane)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            plane = ExecutionPlane.Unspecified;
            return false;
        }

        return TryParseWireCode(value.AsSpan(), out plane);
    }

    /// <summary>
    /// Attempts to parse a character span wire code into an <see cref="ExecutionPlane"/> value without heap allocations.
    /// </summary>
    /// <param name="value">The character span containing the wire code.</param>
    /// <param name="plane">When this method returns, contains the parsed <see cref="ExecutionPlane"/> if successful; otherwise, <see cref="ExecutionPlane.Unspecified"/>.</param>
    /// <returns><see langword="true"/> if a non-empty wire code was recognized; otherwise, <see langword="false"/>.</returns>
    public static bool TryParseWireCode(ReadOnlySpan<char> value, out ExecutionPlane plane)
    {
        var trimmed = value.Trim();
        if (trimmed.IsEmpty)
        {
            plane = ExecutionPlane.Unspecified;
            return false;
        }

        if (trimmed.Equals("CONTROL", StringComparison.OrdinalIgnoreCase))
        {
            plane = ExecutionPlane.Control;
            return true;
        }

        if (trimmed.Equals("TENANT", StringComparison.OrdinalIgnoreCase))
        {
            plane = ExecutionPlane.Tenant;
            return true;
        }

        if (trimmed.Equals("M2M", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("SERVICE", StringComparison.OrdinalIgnoreCase))
        {
            plane = ExecutionPlane.M2M;
            return true;
        }

        if (trimmed.Equals("BOOTSTRAP", StringComparison.OrdinalIgnoreCase))
        {
            plane = ExecutionPlane.Bootstrap;
            return true;
        }

        plane = ExecutionPlane.Unspecified;
        return false;
    }
}
