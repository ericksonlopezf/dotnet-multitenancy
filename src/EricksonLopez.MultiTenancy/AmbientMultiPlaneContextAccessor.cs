// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides a thread-safe and async-flow-safe <see cref="IMultiPlaneContextAccessor"/> backed by <see cref="AsyncLocal{T}"/>
/// with parent-linked scope nodes and optional fallback resolution for HTTP request scopes.
/// </summary>
public sealed class AmbientMultiPlaneContextAccessor : IMultiPlaneContextAccessor
{
    private static readonly AsyncLocal<MultiPlaneContextScope?> _ambientHead = new();
    private readonly Func<IMultiPlaneContext>? _fallbackResolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="AmbientMultiPlaneContextAccessor"/> class.
    /// </summary>
    /// <param name="fallbackResolver">An optional delegate invoked when no explicit ambient scope is active.</param>
    public AmbientMultiPlaneContextAccessor(Func<IMultiPlaneContext>? fallbackResolver = null)
    {
        _fallbackResolver = fallbackResolver;
    }

    /// <inheritdoc />
    public IMultiPlaneContext Current =>
        GetActiveNode()?.Context
        ?? _fallbackResolver?.Invoke()
        ?? MultiPlaneExecutionContext.Empty;

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public IDisposable BeginScope(IMultiPlaneContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var parent = GetActiveNode();
        var node = new MultiPlaneContextScope(context, parent, static () => PruneDisposedHead());
        _ambientHead.Value = node;
        return node;
    }

    private static MultiPlaneContextScope? GetActiveNode()
    {
        var node = _ambientHead.Value;
        while (node is not null && node.IsDisposed)
        {
            node = node.Parent;
        }

        return node;
    }

    private static void PruneDisposedHead()
    {
        var current = _ambientHead.Value;
        if (current is not null && current.IsDisposed)
        {
            while (current is not null && current.IsDisposed)
            {
                current = current.Parent;
            }

            _ambientHead.Value = current;
        }
    }
}
