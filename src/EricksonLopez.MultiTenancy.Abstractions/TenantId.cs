// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics.CodeAnalysis;
using EricksonLopez.Result;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Represents an immutable, strongly-typed tenant identifier backed by a <see cref="Guid"/>.
/// </summary>
/// <remarks>
/// An uninitialized <see langword="default"/>(<see cref="TenantId"/>) instance equals <see cref="Empty"/>
/// (<see cref="IsEmpty"/> is <see langword="true"/>). Use <see cref="NewId"/>, <see cref="Create(Guid)"/>,
/// or <see cref="From(Guid)"/> to construct valid non-empty identifiers.
/// </remarks>
[System.ComponentModel.TypeConverter(typeof(Serialization.TenantIdTypeConverter))]
[System.Text.Json.Serialization.JsonConverter(typeof(Serialization.TenantIdJsonConverter))]
public readonly record struct TenantId : IEquatable<TenantId>, IComparable<TenantId>, IComparable, ISpanParsable<TenantId>, IFormattable, ISpanFormattable, IUtf8SpanFormattable
{
    /// <summary>
    /// Gets the underlying <see cref="Guid"/> value of this tenant identifier.
    /// </summary>
    public Guid Value { get; }

    /// <summary>
    /// Gets a value indicating whether this identifier is empty.
    /// </summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>
    /// Represents an empty, unassigned tenant identifier.
    /// </summary>
    public static readonly TenantId Empty = new(Guid.Empty);

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantId"/> struct with the specified GUID value.
    /// </summary>
    /// <param name="value">The underlying GUID value.</param>
    public TenantId(Guid value)
    {
        Value = value;
    }

    /// <summary>
    /// Creates a new <see cref="TenantId"/> from the specified GUID value.
    /// </summary>
    /// <param name="value">The GUID value to wrap.</param>
    /// <returns>A new <see cref="TenantId"/> instance.</returns>
    /// <exception cref="ArgumentException"><paramref name="value"/> is <see cref="Guid.Empty"/>.</exception>
    public static TenantId Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("Tenant identifier cannot be an empty GUID.", nameof(value));
        }

        return new TenantId(value);
    }

    /// <summary>
    /// Creates a new <see cref="TenantId"/> by parsing a GUID string representation.
    /// </summary>
    /// <remarks>
    /// Accepts standard GUID formats: D, N, B, P, X.
    /// </remarks>
    /// <param name="value">The string representation of the GUID to parse.</param>
    /// <returns>A new <see cref="TenantId"/> instance.</returns>
    /// <exception cref="ArgumentException"><paramref name="value"/> is <see langword="null"/>, empty, consists only of white-space characters, or is not a valid GUID.</exception>
    public static TenantId Create(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Tenant identifier cannot be null or whitespace.", nameof(value));
        }

        if (!Guid.TryParse(value, out var guid) || guid == Guid.Empty)
        {
            throw new ArgumentException($"'{TenantErrors.SanitizeUntrustedValue(value)}' is not a valid tenant identifier. Expected a non-empty GUID.", nameof(value));
        }

        return new TenantId(guid);
    }

    /// <summary>
    /// Creates a new <see cref="TenantId"/> by parsing a character span representation of a GUID.
    /// </summary>
    /// <param name="value">The character span representation of the GUID to parse.</param>
    /// <returns>A new <see cref="TenantId"/> instance.</returns>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty, consists only of white-space characters, or is not a valid GUID.</exception>
    public static TenantId Create(ReadOnlySpan<char> value)
    {
        if (value.IsWhiteSpace())
        {
            throw new ArgumentException("Tenant identifier cannot be empty or whitespace.", nameof(value));
        }

        if (!Guid.TryParse(value, out var guid) || guid == Guid.Empty)
        {
            throw new ArgumentException($"'{TenantErrors.SanitizeUntrustedSpan(value)}' is not a valid tenant identifier. Expected a non-empty GUID.", nameof(value));
        }

        return new TenantId(guid);
    }

    /// <summary>
    /// Parses a string into a <see cref="TenantId"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <returns>The parsed <see cref="TenantId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException"><paramref name="s"/> is not a valid GUID or represents an empty GUID.</exception>
    public static TenantId Parse(string s) => Parse(s, null);

    /// <summary>
    /// Parses a string into a <see cref="TenantId"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="provider">An optional format provider.</param>
    /// <returns>The parsed <see cref="TenantId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException"><paramref name="s"/> is not a valid GUID or represents an empty GUID.</exception>
    public static TenantId Parse(string s, IFormatProvider? provider)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (string.IsNullOrWhiteSpace(s) || !Guid.TryParse(s, provider, out var guid) || guid == Guid.Empty)
        {
            throw new FormatException($"'{TenantErrors.SanitizeUntrustedValue(s)}' is not a valid non-empty tenant identifier.");
        }

        return new TenantId(guid);
    }

    /// <summary>
    /// Attempts to parse a string into a <see cref="TenantId"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="provider">An optional format provider.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="TenantId"/> if successful; otherwise, <see cref="Empty"/>.</param>
    /// <returns><see langword="true"/> if parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out TenantId result)
    {
        if (string.IsNullOrWhiteSpace(s) || !Guid.TryParse(s, provider, out var guid) || guid == Guid.Empty)
        {
            result = Empty;
            return false;
        }

        result = new TenantId(guid);
        return true;
    }

    /// <summary>
    /// Parses a character span into a <see cref="TenantId"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <returns>The parsed <see cref="TenantId"/>.</returns>
    /// <exception cref="FormatException"><paramref name="s"/> is not a valid GUID or represents an empty GUID.</exception>
    public static TenantId Parse(ReadOnlySpan<char> s) => Parse(s, null);

    /// <summary>
    /// Parses a character span into a <see cref="TenantId"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider.</param>
    /// <returns>The parsed <see cref="TenantId"/>.</returns>
    /// <exception cref="FormatException"><paramref name="s"/> is not a valid GUID or represents an empty GUID.</exception>
    public static TenantId Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
    {
        if (s.IsWhiteSpace() || !Guid.TryParse(s, provider, out var guid) || guid == Guid.Empty)
        {
            throw new FormatException($"'{TenantErrors.SanitizeUntrustedSpan(s)}' is not a valid non-empty tenant identifier.");
        }

        return new TenantId(guid);
    }

    /// <summary>
    /// Attempts to parse a character span into a <see cref="TenantId"/>.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="provider">An optional format provider.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="TenantId"/> if successful; otherwise, <see cref="Empty"/>.</param>
    /// <returns><see langword="true"/> if parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out TenantId result)
    {
        if (s.IsWhiteSpace() || !Guid.TryParse(s, provider, out var guid) || guid == Guid.Empty)
        {
            result = Empty;
            return false;
        }

        result = new TenantId(guid);
        return true;
    }

    /// <summary>
    /// Attempts to parse a string into a <see cref="TenantId"/> using the default format provider.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="TenantId"/> if successful; otherwise, <see cref="Empty"/>.</param>
    /// <returns><see langword="true"/> if parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse([NotNullWhen(true)] string? s, out TenantId result) => TryParse(s, null, out result);

    /// <summary>
    /// Attempts to parse a character span into a <see cref="TenantId"/> using the default format provider.
    /// </summary>
    /// <param name="s">The span of characters to parse.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="TenantId"/> if successful; otherwise, <see cref="Empty"/>.</param>
    /// <returns><see langword="true"/> if parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, out TenantId result) => TryParse(s, null, out result);

    /// <summary>
    /// Generates a new unique <see cref="TenantId"/> backed by a time-ordered UUIDv7.
    /// </summary>
    /// <returns>A new unique <see cref="TenantId"/> instance.</returns>
    public static TenantId NewId() => new(Guid.CreateVersion7());

    /// <summary>
    /// Validates and wraps a non-empty <see cref="Guid"/> into a <see cref="TenantId"/> result.
    /// </summary>
    /// <param name="value">Candidate GUID; <see cref="Guid.Empty"/> is rejected with <see cref="TenantErrors.InvalidId(string?)"/>.</param>
    /// <returns>A successful <see cref="Result{T}"/> containing the wrapped <see cref="TenantId"/>, or a validation failure when <paramref name="value"/> is empty.</returns>
    public static Result<TenantId> From(Guid value)
    {
        if (value == Guid.Empty)
        {
            return TenantErrors.InvalidId("00000000-0000-0000-0000-000000000000");
        }

        return new TenantId(value);
    }

    /// <summary>
    /// Parses a non-empty GUID string into a <see cref="TenantId"/> result without throwing.
    /// </summary>
    /// <param name="value">Candidate GUID text; <see langword="null"/>, whitespace, malformed GUIDs, and <see cref="Guid.Empty"/> fail validation.</param>
    /// <returns>A successful <see cref="Result{T}"/> when <paramref name="value"/> parses to a non-empty GUID; otherwise, a validation failure.</returns>
    public static Result<TenantId> From(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Guid.TryParse(value, out var guid) || guid == Guid.Empty)
        {
            return TenantErrors.InvalidId(value);
        }

        return new TenantId(guid);
    }

    /// <summary>
    /// Creates a <see cref="TenantId"/> from a character span representation wrapped in a <see cref="Result{T}"/>.
    /// </summary>
    /// <param name="value">The character span representation of the GUID to parse.</param>
    /// <returns>A successful <see cref="Result{T}"/> containing the <see cref="TenantId"/> if valid; otherwise, a failure result.</returns>
    public static Result<TenantId> From(ReadOnlySpan<char> value)
    {
        if (value.IsWhiteSpace() || !Guid.TryParse(value, out var guid) || guid == Guid.Empty)
        {
            return TenantErrors.InvalidId(TenantErrors.SanitizeUntrustedSpan(value));
        }

        return new TenantId(guid);
    }

    /// <summary>
    /// Attempts to create a <see cref="TenantId"/> from the specified string representation.
    /// </summary>
    /// <param name="value">The string representation of the GUID to parse.</param>
    /// <param name="tenantId">
    /// When this method returns, contains the parsed <see cref="TenantId"/> if the parse operation succeeded;
    /// otherwise, <see cref="Empty"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the string was successfully parsed; otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryCreate(string? value, out TenantId tenantId)
    {
        if (string.IsNullOrWhiteSpace(value) || !Guid.TryParse(value, out var guid) || guid == Guid.Empty)
        {
            tenantId = Empty;
            return false;
        }

        tenantId = new TenantId(guid);
        return true;
    }

    /// <summary>
    /// Attempts to create a <see cref="TenantId"/> from the specified character span representation.
    /// </summary>
    /// <param name="value">The character span representation of the GUID to parse.</param>
    /// <param name="tenantId">
    /// When this method returns, contains the parsed <see cref="TenantId"/> if the parse operation succeeded;
    /// otherwise, <see cref="Empty"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the character span was successfully parsed; otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryCreate(ReadOnlySpan<char> value, out TenantId tenantId)
    {
        if (value.IsWhiteSpace() || !Guid.TryParse(value, out var guid) || guid == Guid.Empty)
        {
            tenantId = Empty;
            return false;
        }

        tenantId = new TenantId(guid);
        return true;
    }

    /// <summary>
    /// Attempts to create a <see cref="TenantId"/> from the specified <see cref="Guid"/> value.
    /// </summary>
    /// <param name="value">The GUID value to validate.</param>
    /// <param name="tenantId">
    /// When this method returns, contains the created <see cref="TenantId"/> if <paramref name="value"/> is non-empty;
    /// otherwise, <see cref="Empty"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the GUID is not <see cref="Guid.Empty"/>; otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryCreate(Guid value, out TenantId tenantId)
    {
        if (value == Guid.Empty)
        {
            tenantId = Empty;
            return false;
        }

        tenantId = new TenantId(value);
        return true;
    }

    /// <inheritdoc />
    public int CompareTo(TenantId other) => Value.CompareTo(other.Value);

    /// <inheritdoc />
    public int CompareTo(object? obj)
    {
        if (obj is null) return 1;
        if (obj is TenantId other) return CompareTo(other);
        throw new ArgumentException($"Object must be of type {nameof(TenantId)}", nameof(obj));
    }

    /// <summary>
    /// Determines whether a specified <see cref="TenantId"/> is less than another specified <see cref="TenantId"/>.
    /// </summary>
    /// <param name="left">The first identifier to compare.</param>
    /// <param name="right">The second identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <(TenantId left, TenantId right) => left.CompareTo(right) < 0;

    /// <summary>
    /// Determines whether a specified <see cref="TenantId"/> is less than or equal to another specified <see cref="TenantId"/>.
    /// </summary>
    /// <param name="left">The first identifier to compare.</param>
    /// <param name="right">The second identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is less than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator <=(TenantId left, TenantId right) => left.CompareTo(right) <= 0;

    /// <summary>
    /// Determines whether a specified <see cref="TenantId"/> is greater than another specified <see cref="TenantId"/>.
    /// </summary>
    /// <param name="left">The first identifier to compare.</param>
    /// <param name="right">The second identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >(TenantId left, TenantId right) => left.CompareTo(right) > 0;

    /// <summary>
    /// Determines whether a specified <see cref="TenantId"/> is greater than or equal to another specified <see cref="TenantId"/>.
    /// </summary>
    /// <param name="left">The first identifier to compare.</param>
    /// <param name="right">The second identifier to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> is greater than or equal to <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator >=(TenantId left, TenantId right) => left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public override string ToString() => Value.ToString();

    /// <inheritdoc />
    public string ToString(string? format, IFormatProvider? formatProvider = null) => Value.ToString(format, formatProvider);

    /// <summary>
    /// Tries to format the current tenant identifier into the provided character span using the default <c>"D"</c> format.
    /// </summary>
    /// <param name="destination">The span in which to write this instance's value formatted as a span of characters.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written into <paramref name="destination"/>.</param>
    /// <returns><see langword="true"/> if the formatting was successful; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten) =>
        Value.TryFormat(destination, out charsWritten);

    /// <summary>
    /// Tries to format the current tenant identifier into the provided character span using the specified format.
    /// </summary>
    /// <param name="destination">The span in which to write this instance's value formatted as a span of characters.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written into <paramref name="destination"/>.</param>
    /// <param name="format">A span containing the characters that represent a standard format string (<c>"D"</c>, <c>"N"</c>, <c>"B"</c>, <c>"P"</c>, or <c>"X"</c>).</param>
    /// <returns><see langword="true"/> if the formatting was successful; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format) =>
        Value.TryFormat(destination, out charsWritten, format);

    /// <inheritdoc />
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        Value.TryFormat(destination, out charsWritten, format);

    /// <summary>
    /// Tries to format the current tenant identifier as UTF-8 into the provided byte span using the default <c>"D"</c> format.
    /// </summary>
    /// <param name="utf8Destination">The span in which to write this instance's value formatted as UTF-8 bytes.</param>
    /// <param name="bytesWritten">When this method returns, contains the number of bytes written into <paramref name="utf8Destination"/>.</param>
    /// <returns><see langword="true"/> if the formatting was successful; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten) =>
        Value.TryFormat(utf8Destination, out bytesWritten);

    /// <summary>
    /// Tries to format the current tenant identifier as UTF-8 into the provided byte span using the specified format.
    /// </summary>
    /// <param name="utf8Destination">The span in which to write this instance's value formatted as UTF-8 bytes.</param>
    /// <param name="bytesWritten">When this method returns, contains the number of bytes written into <paramref name="utf8Destination"/>.</param>
    /// <param name="format">A span containing the characters that represent a standard format string (<c>"D"</c>, <c>"N"</c>, <c>"B"</c>, <c>"P"</c>, or <c>"X"</c>).</param>
    /// <returns><see langword="true"/> if the formatting was successful; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format) =>
        Value.TryFormat(utf8Destination, out bytesWritten, format);

    /// <inheritdoc />
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        Value.TryFormat(utf8Destination, out bytesWritten, format);

    /// <summary>
    /// Implicitly converts a <see cref="TenantId"/> to its underlying <see cref="Guid"/> value.
    /// </summary>
    /// <param name="tenantId">The tenant identifier to convert.</param>
    /// <returns>The underlying <see cref="Guid"/> value.</returns>
    public static implicit operator Guid(TenantId tenantId) => tenantId.Value;

    /// <summary>
    /// Explicitly converts a <see cref="Guid"/> to a <see cref="TenantId"/>.
    /// </summary>
    /// <param name="value">The GUID value to convert.</param>
    /// <returns>A new <see cref="TenantId"/> initialized with the specified GUID.</returns>
    public static explicit operator TenantId(Guid value) => new(value);
}
