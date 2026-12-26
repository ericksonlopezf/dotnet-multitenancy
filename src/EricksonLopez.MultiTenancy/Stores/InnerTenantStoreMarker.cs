// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;

namespace EricksonLopez.MultiTenancy.Stores;

/// <summary>
/// Internal marker service holding the undecorated inner <see cref="ITenantStore{TTenant}"/> instance
/// so <see cref="CachedTenantStoreExtensions.AddCachedTenantStore{TTenant}"/> is idempotent and trim-safe.
/// </summary>
/// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
internal sealed class InnerTenantStoreMarker<TTenant> : IDisposable, IAsyncDisposable
    where TTenant : class, ITenantInfo
{
    private readonly bool _disposeInner;

    public InnerTenantStoreMarker(ITenantStore<TTenant> store, bool disposeInner = true)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
        _disposeInner = disposeInner;
    }

    public ITenantStore<TTenant> Store { get; }

    public void Dispose()
    {
        if (_disposeInner && Store is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposeInner)
        {
            if (Store is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else if (Store is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
