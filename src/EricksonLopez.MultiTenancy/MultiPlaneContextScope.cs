// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Represents an idempotent, parent-linked scope node that tracks disposal state atomically across asynchronous execution flows.
/// </summary>
internal sealed class MultiPlaneContextScope : IDisposable
{
    private readonly Action _onDisposed;
    private int _disposed;

    public MultiPlaneContextScope(
        IMultiPlaneContext context,
        MultiPlaneContextScope? parent,
        Action onDisposed)
    {
        Context = context;
        Parent = parent;
        _onDisposed = onDisposed;
    }

    public IMultiPlaneContext Context { get; }

    public MultiPlaneContextScope? Parent { get; }

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _onDisposed();
        }
    }
}
