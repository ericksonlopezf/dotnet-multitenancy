// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Represents the default implementation of <see cref="ITenantScope"/> wrapping a DI scope with a bound tenant context.
/// </summary>
internal sealed class DefaultTenantScope : ITenantScope
{
    private readonly IServiceScope _scope;
    private readonly IDisposable _ambientScope;
    private readonly IDisposable? _multiPlaneScope;
    private int _disposed;

    /// <inheritdoc />
    public IServiceProvider ServiceProvider => _scope.ServiceProvider;

    /// <inheritdoc />
    public ITenantContext TenantContext { get; }

    internal DefaultTenantScope(
        IServiceScope scope,
        ITenantContext tenantContext,
        IDisposable ambientScope,
        IDisposable? multiPlaneScope)
    {
        _scope = scope;
        TenantContext = tenantContext;
        _ambientScope = ambientScope;
        _multiPlaneScope = multiPlaneScope;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _multiPlaneScope?.Dispose();
            _ambientScope.Dispose();
            _scope.Dispose();
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _multiPlaneScope?.Dispose();
            _ambientScope.Dispose();

            if (_scope is IAsyncDisposable asyncDisposable)
            {
                return asyncDisposable.DisposeAsync();
            }

            _scope.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}
