// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Represents standard tenant metadata in a multi-tenant system.
/// </summary>
public record class TenantInfo : ITenantInfo
{
    private IReadOnlyDictionary<string, string> _properties = ReadOnlyDictionary<string, string>.Empty;

    /// <inheritdoc />
    public TenantId Id { get; init; }

    /// <inheritdoc />
    public string Name { get; init; } = string.Empty;

    /// <inheritdoc />
    public string? ConnectionString { get; init; }

    /// <inheritdoc />
    public bool IsActive { get; init; } = true;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> Properties
    {
        get => _properties;
        init => _properties = CopyProperties(value);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantInfo"/> class with default values.
    /// </summary>
    public TenantInfo() { }

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantInfo"/> class with the specified metadata.
    /// </summary>
    /// <param name="id">The unique tenant identifier.</param>
    /// <param name="name">The tenant display name.</param>
    /// <param name="connectionString">The optional database connection string for database-per-tenant deployments.</param>
    /// <param name="isActive">A value indicating whether the tenant is active.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public TenantInfo(TenantId id, string name, string? connectionString = null, bool isActive = true)
    {
        ArgumentNullException.ThrowIfNull(name);
        Id = id;
        Name = name;
        ConnectionString = connectionString;
        IsActive = isActive;
    }

    /// <summary>
    /// Appends member representations of <see cref="TenantInfo"/> while redacting non-empty connection strings.
    /// </summary>
    /// <param name="builder">The destination string builder.</param>
    /// <returns><see langword="true"/> when members were written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    protected virtual bool PrintMembers(StringBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Append("Id = ").Append(Id.ToString());
        builder.Append(", Name = ").Append(Name);
        builder.Append(", ConnectionString = ").Append(string.IsNullOrEmpty(ConnectionString) ? ConnectionString : "[REDACTED]");
        builder.Append(", IsActive = ").Append(IsActive ? "True" : "False");
        builder.Append(", Properties = ").Append(Properties);
        return true;
    }

    private static ReadOnlyDictionary<string, string> CopyProperties(IReadOnlyDictionary<string, string>? source)
    {
        if (source is null || source.Count == 0)
        {
            return ReadOnlyDictionary<string, string>.Empty;
        }

        var comparer = (source as Dictionary<string, string>)?.Comparer;
        var copy = new Dictionary<string, string>(source.Count, comparer);
        foreach (var kvp in source)
        {
            copy[kvp.Key] = kvp.Value;
        }

        return new ReadOnlyDictionary<string, string>(copy);
    }
}
