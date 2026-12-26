// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;

namespace EricksonLopez.MultiTenancy.Caching;

/// <summary>
/// Internal marker service holding the undecorated inner <see cref="IDistributedCache"/> instance.
/// Preserves the service lifetime and disposal lifecycle of an inner cache registered via factory delegate.
/// </summary>
internal sealed class InnerDistributedCacheMarker : IDisposable, IAsyncDisposable
{
    private readonly bool _disposeInner;

    /// <summary>
    /// Initializes a new instance of the <see cref="InnerDistributedCacheMarker"/> class.
    /// </summary>
    /// <param name="cache">The resolved inner distributed cache instance.</param>
    /// <param name="disposeInner">Indicates whether to dispose the inner cache when this marker is disposed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cache"/> is <see langword="null"/>.</exception>
    public InnerDistributedCacheMarker(IDistributedCache cache, bool disposeInner = true)
    {
        Cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _disposeInner = disposeInner;
    }

    /// <summary>
    /// Gets the undecorated inner <see cref="IDistributedCache"/> instance.
    /// </summary>
    public IDistributedCache Cache { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposeInner && Cache is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposeInner)
        {
            if (Cache is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else if (Cache is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
