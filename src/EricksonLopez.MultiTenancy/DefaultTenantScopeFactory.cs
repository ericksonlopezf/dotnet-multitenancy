// Copyright © Erickson Lopez. MIT License.
using System;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides a factory that creates isolated dependency injection scopes with pre-populated tenant context for background jobs and message consumers.
/// </summary>
public sealed class DefaultTenantScopeFactory : ITenantScopeFactory
{
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultTenantScopeFactory"/> class.
    /// </summary>
    /// <param name="scopeFactory">The root service scope factory.</param>
    /// <exception cref="ArgumentNullException"><paramref name="scopeFactory"/> is <see langword="null"/>.</exception>
    public DefaultTenantScopeFactory(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="tenant"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tenant"/> has an empty identifier.</exception>
    /// <exception cref="TenantInactiveException"><paramref name="tenant"/> is inactive.</exception>
    public ITenantScope CreateScope(ITenantInfo tenant, TenantResolutionSource source = TenantResolutionSource.ExplicitScope)
    {
        ArgumentNullException.ThrowIfNull(tenant);

        if (tenant.Id.IsEmpty)
        {
            throw new ArgumentException("Tenant must have a valid, non-empty identifier.", nameof(tenant));
        }

        if (!tenant.IsActive)
        {
            throw new TenantInactiveException(tenant.Id);
        }

        var scope = _scopeFactory.CreateScope();
        IDisposable? multiPlaneScope = null;
        IDisposable? ambientScope = null;

        try
        {
            var context = new TenantContext<ITenantInfo>(tenant, source);

            var accessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
            accessor.TenantContext = context;

            var multiPlaneAccessor = scope.ServiceProvider.GetService<IMultiPlaneContextAccessor>();
            if (multiPlaneAccessor is not null)
            {
                var multiPlaneContext = MultiPlaneExecutionContext.ForTenant(
                    tenant.Id,
                    isAuthenticated: true,
                    isBackgroundExecution: true);
                multiPlaneScope = multiPlaneAccessor.BeginScope(multiPlaneContext);
            }

            ambientScope = AmbientTenantContextHolder.PushTenantScope(context);
            return new DefaultTenantScope(scope, context, ambientScope, multiPlaneScope);
        }
        catch
        {
            ambientScope?.Dispose();
            multiPlaneScope?.Dispose();
            scope.Dispose();
            throw;
        }
    }
}
