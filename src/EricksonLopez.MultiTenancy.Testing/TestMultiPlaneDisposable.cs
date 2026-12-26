// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading;

namespace EricksonLopez.MultiTenancy.Testing;

/// <summary>
/// Idempotent parent-linked scope node used internally by <see cref="TestMultiPlaneContext"/>.
/// </summary>
internal sealed class TestMultiPlaneDisposable : IDisposable
{
    private int _disposed;

    public TestMultiPlaneDisposable(
        IMultiPlaneContext context,
        TestMultiPlaneDisposable? parent,
        int epoch)
    {
        Context = context;
        Parent = parent;
        Epoch = epoch;
    }

    public IMultiPlaneContext Context { get; }

    public TestMultiPlaneDisposable? Parent { get; }

    public int Epoch { get; }

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
    }
}
