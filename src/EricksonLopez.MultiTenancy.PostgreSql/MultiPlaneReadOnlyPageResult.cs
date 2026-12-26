// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Represents the materialized items and total matching row count returned from a single-roundtrip pipelined read-only RLS pagination query.
/// </summary>
/// <typeparam name="T">The projected row model type.</typeparam>
public sealed class MultiPlaneReadOnlyPageResult<T>
{
    /// <summary>
    /// Gets the materialized page items.
    /// </summary>
    public IReadOnlyList<T> Items { get; }

    /// <summary>
    /// Gets the total unpaged row count matching the filter criteria.
    /// </summary>
    public long TotalCount { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="MultiPlaneReadOnlyPageResult{T}"/> class.
    /// </summary>
    /// <param name="items">The materialized page items.</param>
    /// <param name="totalCount">The total unpaged row count.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="totalCount"/> is negative.</exception>
    public MultiPlaneReadOnlyPageResult(IReadOnlyList<T> items, long totalCount)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (totalCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalCount), totalCount, "Total count cannot be negative.");
        }

        Items = items;
        TotalCount = totalCount;
    }
}
