// Copyright © Erickson Lopez. MIT License.
using System;
using System.Linq;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Caching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Provides extension methods for registering <see cref="TenantDistributedCacheDecorator"/> in an <see cref="IServiceCollection"/>.
/// </summary>
public static class TenantDistributedCacheServiceCollectionExtensions
{
    private static readonly Func<IServiceProvider, object> _decoratorCacheFactory = static sp =>
    {
        var marker = sp.GetRequiredService<InnerDistributedCacheMarker>();
        var accessor = sp.GetRequiredService<ITenantContextAccessor>();
        return new TenantDistributedCacheDecorator(marker.Cache, accessor);
    };

    /// <summary>
    /// Decorates the registered <see cref="IDistributedCache"/> with multi-tenant key partitioning.
    /// Registers the decorator with <see cref="ServiceLifetime.Scoped"/> lifetime to prevent captive singleton dependencies on <see cref="ITenantContextAccessor"/>.
    /// </summary>
    /// <param name="services">The service collection containing the distributed cache registration to decorate.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><see cref="IDistributedCache"/> is not registered in <paramref name="services"/>.</exception>
    public static IServiceCollection AddTenantDistributedCache(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var descriptor = services.LastOrDefault(static d => !d.IsKeyedService && d.ServiceType == typeof(IDistributedCache));
        if (descriptor is null)
        {
            throw new InvalidOperationException("IDistributedCache is not registered. Register a distributed cache provider (e.g., AddDistributedMemoryCache) prior to decorating.");
        }

        if (descriptor.ImplementationType == typeof(TenantDistributedCacheDecorator)
            || ReferenceEquals(descriptor.ImplementationFactory, _decoratorCacheFactory))
        {
            return services;
        }

        RemoveNonKeyedDescriptors(services, typeof(InnerDistributedCacheMarker));

        if (descriptor.ImplementationInstance is not null)
        {
            var instance = (IDistributedCache)descriptor.ImplementationInstance;
            services.Add(ServiceDescriptor.Describe(
                typeof(InnerDistributedCacheMarker),
                _ => new InnerDistributedCacheMarker(instance, disposeInner: false),
                ServiceLifetime.Singleton));
        }
        else if (descriptor.ImplementationFactory is not null)
        {
            var factory = descriptor.ImplementationFactory;
            services.Add(ServiceDescriptor.Describe(
                typeof(InnerDistributedCacheMarker),
                sp => new InnerDistributedCacheMarker((IDistributedCache)factory(sp), disposeInner: true),
                descriptor.Lifetime));
        }
        else if (descriptor.ImplementationType is not null)
        {
            var implType = descriptor.ImplementationType;
            services.TryAdd(ServiceDescriptor.Describe(implType, implType, descriptor.Lifetime));
            services.Add(ServiceDescriptor.Describe(
                typeof(InnerDistributedCacheMarker),
                sp => new InnerDistributedCacheMarker((IDistributedCache)sp.GetRequiredService(implType), disposeInner: false),
                descriptor.Lifetime));
        }

        RemoveNonKeyedDescriptors(services, typeof(IDistributedCache));

        services.Add(ServiceDescriptor.Describe(
            typeof(IDistributedCache),
            _decoratorCacheFactory,
            ServiceLifetime.Scoped));

        return services;
    }

    /// <summary>
    /// Alias for <see cref="AddTenantDistributedCache(IServiceCollection)"/>.
    /// Decorates the registered <see cref="IDistributedCache"/> with multi-tenant key partitioning.
    /// </summary>
    /// <param name="services">The service collection containing the distributed cache registration to decorate.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><see cref="IDistributedCache"/> is not registered in <paramref name="services"/>.</exception>
    public static IServiceCollection AddMultiTenantDistributedCache(this IServiceCollection services)
    {
        return services.AddTenantDistributedCache();
    }

    private static void RemoveNonKeyedDescriptors(IServiceCollection services, Type serviceType)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var current = services[i];
            if (!current.IsKeyedService && current.ServiceType == serviceType)
            {
                services.RemoveAt(i);
            }
        }
    }
}
