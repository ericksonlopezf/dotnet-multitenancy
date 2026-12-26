// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;

namespace EricksonLopez.MultiTenancy.Features;

/// <summary>
/// Represents an immutable, case-insensitive feature flag identifier evaluated against an active tenant or company scope.
/// </summary>
/// <remarks>
/// Comparisons use <see cref="StringComparison.OrdinalIgnoreCase"/>. A <see langword="default"/>(<see cref="FeatureFlag"/>)
/// instance is uninitialized, has an empty <see cref="Code"/>, and reports <see langword="true"/> for <see cref="IsEmpty"/>.
/// </remarks>
public readonly struct FeatureFlag : IEquatable<FeatureFlag>
{
    private readonly string? _code;

    /// <summary>
    /// Initializes a new instance of the <see cref="FeatureFlag"/> struct.
    /// </summary>
    /// <param name="code">The non-empty canonical feature code; leading and trailing whitespace is trimmed.</param>
    /// <exception cref="ArgumentException"><paramref name="code"/> is <see langword="null"/>, empty, or consists only of white-space characters.</exception>
    public FeatureFlag(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Feature flag code cannot be null or whitespace.", nameof(code));
        }

        _code = code.Trim();
    }

    /// <summary>
    /// Gets the canonical feature flag code.
    /// </summary>
    public string Code => _code ?? string.Empty;

    /// <summary>
    /// Gets a value indicating whether this <see cref="FeatureFlag"/> is uninitialized (<c>default</c>).
    /// </summary>
    public bool IsEmpty => Code.Length == 0;

    /// <inheritdoc />
    public bool Equals(FeatureFlag other) =>
        string.Equals(Code, other.Code, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override bool Equals(object? obj) =>
        obj is FeatureFlag other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() =>
        StringComparer.OrdinalIgnoreCase.GetHashCode(Code);

    /// <inheritdoc />
    public override string ToString() => Code;

    /// <summary>
    /// Determines whether two <see cref="FeatureFlag"/> values are equal using case-insensitive ordinal comparison.
    /// </summary>
    /// <param name="left">The first <see cref="FeatureFlag"/> to compare.</param>
    /// <param name="right">The second <see cref="FeatureFlag"/> to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> and <paramref name="right"/> are equal; otherwise, <see langword="false"/>.</returns>
    public static bool operator ==(FeatureFlag left, FeatureFlag right) => left.Equals(right);

    /// <summary>
    /// Determines whether two <see cref="FeatureFlag"/> values are not equal using case-insensitive ordinal comparison.
    /// </summary>
    /// <param name="left">The first <see cref="FeatureFlag"/> to compare.</param>
    /// <param name="right">The second <see cref="FeatureFlag"/> to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> and <paramref name="right"/> are not equal; otherwise, <see langword="false"/>.</returns>
    public static bool operator !=(FeatureFlag left, FeatureFlag right) => !left.Equals(right);
}
