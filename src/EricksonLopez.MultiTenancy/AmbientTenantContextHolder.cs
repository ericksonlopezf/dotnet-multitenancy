// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides an ambient context holder for background job scopes and decoupled workers where <c>HttpContext</c> is unavailable.
/// </summary>
public static class AmbientTenantContextHolder
{
    private static readonly AsyncLocal<ScopeNode?> _head = new();

    /// <summary>
    /// Gets the active ambient tenant context for the current asynchronous execution flow.
    /// Mutation is restricted to internal scope lifecycle managers.
    /// </summary>
    public static ITenantContext? Current
    {
        get => GetActiveNode()?.Context;
        internal set => _head.Value = value is null ? null : new ScopeNode(value, parent: null);
    }

    /// <summary>
    /// Enters a safe ambient tenant scope that guarantees restoration of the nearest undisposed ancestor context upon disposal.
    /// </summary>
    /// <param name="context">The tenant context to establish as ambient.</param>
    /// <returns>An <see cref="IDisposable"/> token that marks this scope disposed and unwinds to the nearest undisposed ancestor.</returns>
    public static IDisposable SetCurrentScoped(ITenantContext? context)
    {
        var parent = GetActiveNode();
        var node = new ScopeNode(context, parent);
        _head.Value = node;
        return node;
    }

    internal static IDisposable PushTenantScope(ITenantContext context)
    {
        var parent = GetActiveNode();
        while (parent is not null && parent.Context is { IsResolved: false })
        {
            parent = parent.Parent;
        }

        var node = new ScopeNode(context, parent);
        _head.Value = node;
        return node;
    }

    private static ScopeNode? GetActiveNode()
    {
        var node = _head.Value;
        while (node is not null && node.IsDisposed)
        {
            node = node.Parent;
        }

        return node;
    }

    private static void PruneDisposedHead()
    {
        var current = _head.Value;
        if (current is not null && current.IsDisposed)
        {
            while (current is not null && current.IsDisposed)
            {
                current = current.Parent;
            }

            _head.Value = current;
        }
    }

    private sealed class ScopeNode : IDisposable
    {
        private int _disposed;

        public ScopeNode(ITenantContext? context, ScopeNode? parent)
        {
            Context = context;
            Parent = parent;
        }

        public ITenantContext? Context { get; }

        public ScopeNode? Parent { get; }

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                PruneDisposedHead();
            }
        }
    }
}
