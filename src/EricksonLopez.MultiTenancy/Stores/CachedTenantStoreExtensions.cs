// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.Stores;

/// <summary>
/// Provides extension methods for registering <see cref="CachedTenantStore{TTenant}"/> in an <see cref="IServiceCollection"/>.
/// </summary>
public static class CachedTenantStoreExtensions
{
    private static class DecoratorFactories<TTenant>
        where TTenant : class, ITenantInfo
    {
        public static readonly Func<IServiceProvider, object> TypedStore =
            static provider => provider.GetRequiredService<CachedTenantStore<TTenant>>();

        public static readonly Func<IServiceProvider, object> UntypedStore =
            static provider => provider.GetRequiredService<CachedTenantStore<TTenant>>();

        public static readonly Func<IServiceProvider, object> TypedLookup =
            static provider => provider.GetRequiredService<CachedTenantStore<TTenant>>();

        public static readonly Func<IServiceProvider, object> UntypedLookup =
            static provider => provider.GetRequiredService<CachedTenantStore<TTenant>>();
    }

    /// <summary>
    /// Decorates the registered <see cref="ITenantStore{TTenant}"/>, <see cref="ITenantStore"/>,
    /// <see cref="ITenantLookupStore{TTenant}"/>, and <see cref="ITenantLookupStore"/> with an <see cref="IMemoryCache"/> decorator.
    /// </summary>
    /// <remarks>
    /// Idempotent when called multiple times on the same store registration. Shares stampede-prevention striped locks
    /// and invalidation tokens across dependency injection scopes.
    /// </remarks>
    /// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
    /// <param name="services">The service collection containing the store to decorate.</param>
    /// <param name="configureOptions">An optional configuration action for cache options.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No <see cref="ITenantStore{TTenant}"/> is registered in <paramref name="services"/>.</exception>
    public static IServiceCollection AddCachedTenantStore<TTenant>(
        this IServiceCollection services,
        Action<CachedTenantStoreOptions>? configureOptions = null)
        where TTenant : class, ITenantInfo
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configureOptions is not null)
        {
            services.Configure(configureOptions);
        }

        var descriptor = services.LastOrDefault(static d => !d.IsKeyedService && d.ServiceType == typeof(ITenantStore<TTenant>));
        if (descriptor is null)
        {
            throw new InvalidOperationException($"No {typeof(ITenantStore<TTenant>).Name} is registered to decorate with a cache.");
        }

        if (ReferenceEquals(descriptor.ImplementationFactory, DecoratorFactories<TTenant>.TypedStore))
        {
            return services;
        }

        RemoveNonKeyedDescriptors(services, typeof(InnerTenantStoreMarker<TTenant>));
        RemoveNonKeyedDescriptors(services, typeof(CachedTenantStore<TTenant>));

        if (descriptor.ImplementationInstance is not null)
        {
            var instance = (ITenantStore<TTenant>)descriptor.ImplementationInstance;
            services.Add(ServiceDescriptor.Describe(
                typeof(InnerTenantStoreMarker<TTenant>),
                _ => new InnerTenantStoreMarker<TTenant>(instance, disposeInner: false),
                ServiceLifetime.Singleton));
        }
        else if (descriptor.ImplementationFactory is not null)
        {
            var factory = descriptor.ImplementationFactory;
            services.Add(ServiceDescriptor.Describe(
                typeof(InnerTenantStoreMarker<TTenant>),
                sp => new InnerTenantStoreMarker<TTenant>((ITenantStore<TTenant>)factory(sp), disposeInner: true),
                descriptor.Lifetime));
        }
        else if (descriptor.ImplementationType is not null)
        {
            var implType = descriptor.ImplementationType;
            services.TryAdd(ServiceDescriptor.Describe(implType, implType, descriptor.Lifetime));
            services.Add(ServiceDescriptor.Describe(
                typeof(InnerTenantStoreMarker<TTenant>),
                sp => new InnerTenantStoreMarker<TTenant>((ITenantStore<TTenant>)sp.GetRequiredService(implType), disposeInner: false),
                descriptor.Lifetime));
        }

        var sharedLocks = CachedTenantStore<TTenant>.CreateStripedLocks();
        var sharedTenantTokens = new ConcurrentDictionary<TenantId, CancellationTokenSource>();
        var sharedIdentifierMap = new ConcurrentDictionary<string, TenantId>(StringComparer.Ordinal);

        services.Add(ServiceDescriptor.Describe(
            typeof(CachedTenantStore<TTenant>),
            provider =>
            {
                var marker = provider.GetRequiredService<InnerTenantStoreMarker<TTenant>>();
                var cache = provider.GetRequiredService<IMemoryCache>();
                var options = provider.GetService<IOptions<CachedTenantStoreOptions>>();
                return new CachedTenantStore<TTenant>(
                    marker.Store,
                    cache,
                    options,
                    sharedLocks,
                    sharedTenantTokens,
                    sharedIdentifierMap);
            },
            descriptor.Lifetime));

        RemoveNonKeyedDescriptors(services, typeof(ITenantStore<TTenant>));
        services.Add(ServiceDescriptor.Describe(
            typeof(ITenantStore<TTenant>),
            DecoratorFactories<TTenant>.TypedStore,
            descriptor.Lifetime));

        RemoveNonKeyedDescriptors(services, typeof(ITenantStore));
        services.Add(ServiceDescriptor.Describe(
            typeof(ITenantStore),
            DecoratorFactories<TTenant>.UntypedStore,
            descriptor.Lifetime));

        if (services.Any(static d => !d.IsKeyedService && d.ServiceType == typeof(ITenantLookupStore<TTenant>)))
        {
            RemoveNonKeyedDescriptors(services, typeof(ITenantLookupStore<TTenant>));
            services.Add(ServiceDescriptor.Describe(
                typeof(ITenantLookupStore<TTenant>),
                DecoratorFactories<TTenant>.TypedLookup,
                descriptor.Lifetime));
        }

        if (services.Any(static d => !d.IsKeyedService && d.ServiceType == typeof(ITenantLookupStore)))
        {
            RemoveNonKeyedDescriptors(services, typeof(ITenantLookupStore));
            services.Add(ServiceDescriptor.Describe(
                typeof(ITenantLookupStore),
                DecoratorFactories<TTenant>.UntypedLookup,
                descriptor.Lifetime));
        }

        return services;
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
