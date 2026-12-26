// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides extension methods for configuring multi-tenancy core services in an <see cref="IServiceCollection"/>.
/// </summary>
public static class ServiceCollectionExtensions
{
    private static readonly Lazy<SocketsHttpHandler> _sharedSocketsHandler = new(
        static () => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        });

    private static readonly Lazy<HttpClient> _sharedDefaultHttpClient = new(
        static () => new HttpClient(_sharedSocketsHandler.Value, disposeHandler: false));

    /// <summary>
    /// Registers core multi-tenancy infrastructure services in the service collection.
    /// </summary>
    /// <remarks>
    /// Registers:
    /// <list type="bullet">
    ///   <item><see cref="ITenantContextAccessor"/> as Scoped (<see cref="ScopedTenantContextAccessor"/>)</item>
    ///   <item><see cref="ITenantContext"/> as Scoped (resolved from the accessor)</item>
    ///   <item><see cref="IPlatformAdminContext"/> as Scoped (<see cref="PlatformAdminContext.None"/>)</item>
    ///   <item><see cref="ITenantScopeFactory"/> as Singleton (<see cref="DefaultTenantScopeFactory"/>)</item>
    /// </list>
    /// </remarks>
    /// <param name="services">The service collection to which the services are registered.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddMultiTenancy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Scoped — one accessor per request or DI scope. Write-once semantics.
        services.TryAddScoped<ITenantContextAccessor, ScopedTenantContextAccessor>();

        services.TryAddScoped<ITenantContext>(static sp =>
        {
            var accessor = sp.GetRequiredService<ITenantContextAccessor>();
            return accessor.TenantContext ?? TenantContext.Empty;
        });

        services.TryAddScoped<IPlatformAdminContext>(static _ => PlatformAdminContext.None);

        // Singleton — stateless factory, safe as singleton
        services.TryAddSingleton<ITenantScopeFactory, DefaultTenantScopeFactory>();

        return services;
    }

    /// <summary>
    /// Registers the multi-plane execution context accessor (<see cref="IMultiPlaneContextAccessor"/>) and scoped <see cref="IMultiPlaneContext"/> resolution.
    /// </summary>
    /// <param name="services">The service collection to which the services are registered.</param>
    /// <param name="fallbackResolver">An optional delegate used to resolve an <see cref="IMultiPlaneContext"/> when no explicit ambient scope is active.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddMultiPlaneExecutionContext(
        this IServiceCollection services,
        Func<IServiceProvider, IMultiPlaneContext>? fallbackResolver = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (fallbackResolver is null)
        {
            services.TryAddSingleton<IMultiPlaneContextAccessor>(static _ => new AmbientMultiPlaneContextAccessor());
        }
        else
        {
            services.TryAddScoped<IMultiPlaneContextAccessor>(sp => new AmbientMultiPlaneContextAccessor(() => fallbackResolver(sp)));
        }

        services.TryAddScoped<IMultiPlaneContext>(static sp => sp.GetRequiredService<IMultiPlaneContextAccessor>().Current);

        return services;
    }

    /// <summary>
    /// Registers <see cref="Jobs.IMultiTenantJobExecutor"/> and a scoped <typeparamref name="TDiscovery"/> implementation of <see cref="Jobs.ITenantCompanyDiscoveryService"/>.
    /// </summary>
    /// <typeparam name="TDiscovery">The active company discovery service type.</typeparam>
    /// <param name="services">The service collection to register into.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddMultiTenantJobExecutor<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TDiscovery>(
        this IServiceCollection services)
        where TDiscovery : class, Jobs.ITenantCompanyDiscoveryService
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddMultiTenancy();
        services.AddMultiPlaneExecutionContext();
        services.TryAddScoped<Jobs.ITenantCompanyDiscoveryService, TDiscovery>();

        var accessorDescriptor = services.FirstOrDefault(static d => !d.IsKeyedService && d.ServiceType == typeof(IMultiPlaneContextAccessor));
        var isSingletonAccessor = accessorDescriptor?.Lifetime == ServiceLifetime.Singleton;

        services.TryAddSingleton<Jobs.IMultiTenantJobExecutor>(sp =>
        {
            var rootAccessor = isSingletonAccessor
                ? sp.GetRequiredService<IMultiPlaneContextAccessor>()
                : new AmbientMultiPlaneContextAccessor();
            return new Jobs.MultiTenantJobExecutor(
                sp.GetRequiredService<IServiceScopeFactory>(),
                rootAccessor);
        });

        return services;
    }

    /// <summary>
    /// Registers core multi-tenancy infrastructure services with a strongly-typed tenant model in the service collection.
    /// </summary>
    /// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
    /// <param name="services">The service collection to which the services are registered.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddMultiTenancy<TTenant>(this IServiceCollection services)
        where TTenant : class, ITenantInfo
    {
        // Argument validation is performed by the non-generic AddMultiTenancy overload.
        services.AddMultiTenancy();
        services.TryAddScoped<ITenantContext<TTenant>>(static sp =>
        {
            var accessor = sp.GetRequiredService<ITenantContextAccessor>();
            if (accessor.TenantContext is ITenantContext<TTenant> typedContext)
            {
                return typedContext;
            }

            if (accessor.TenantContext?.Tenant is TTenant typedTenant)
            {
                return new TenantContext<TTenant>(typedTenant, accessor.TenantContext.Source);
            }

            return TenantContext<TTenant>.Empty;
        });

        services.TryAddScoped<TTenant>(static sp =>
        {
            var context = sp.GetRequiredService<ITenantContext<TTenant>>();
            if (context.Tenant is null)
            {
                throw new TenantNotFoundException("Active tenant context is not resolved for this request scope.");
            }

            _ = ((ITenantContext)context).RequiredTenant;
            return context.Tenant;
        });

        return services;
    }

    /// <summary>
    /// Registers an in-memory tenant store in the service collection.
    /// </summary>
    /// <remarks>
    /// Intended for testing, development, and static tenant catalogs.
    /// </remarks>
    /// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
    /// <param name="services">The service collection to which the services are registered.</param>
    /// <param name="configureStore">An optional action to configure or seed the in-memory store.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = "Preserves binary compatibility with existing configureStore optional parameter while adding collection seeding overload.")]
    public static IServiceCollection AddInMemoryTenantStore<TTenant>(
        this IServiceCollection services,
        Action<InMemoryTenantStore<TTenant>>? configureStore = null)
        where TTenant : class, ITenantInfo
    {
        ArgumentNullException.ThrowIfNull(services);

        var store = new InMemoryTenantStore<TTenant>();
        configureStore?.Invoke(store);

        RegisterInMemoryStoreInterfaces(services, store);
        return services;
    }

    /// <summary>
    /// Registers an in-memory tenant store pre-seeded with the specified tenants in the service collection.
    /// </summary>
    /// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
    /// <param name="services">The service collection to which the services are registered.</param>
    /// <param name="tenants">The initial tenant records to seed into the store.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="tenants"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddInMemoryTenantStore<TTenant>(
        this IServiceCollection services,
        IEnumerable<TTenant> tenants)
        where TTenant : class, ITenantInfo
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(tenants);

        var store = new InMemoryTenantStore<TTenant>(tenants);
        RegisterInMemoryStoreInterfaces(services, store);
        return services;
    }

    /// <summary>
    /// Registers a remote HTTP tenant store querying an upstream tenant service in the service collection.
    /// </summary>
    /// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
    /// <param name="services">The service collection to which the services are registered.</param>
    /// <param name="configure">An optional action to configure remote tenant store options.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "JsonTypeInfo<TTenant> and Action<HttpRemoteTenantStoreOptions> are disjoint types with zero overload resolution ambiguity.")]
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = "Preserves binary compatibility with existing single-delegate overload while supporting AOT JsonTypeInfo overload.")]
    public static IServiceCollection AddHttpRemoteTenantStore<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)] TTenant>(
        this IServiceCollection services,
        Action<Stores.HttpRemoteTenantStoreOptions>? configure = null)
        where TTenant : class, ITenantInfo
    {
        return RegisterHttpRemoteTenantStoreCore<TTenant>(services, jsonTypeInfo: null, configure);
    }

    /// <summary>
    /// Registers a remote HTTP tenant store using source-generated JSON metadata for Native AOT environments.
    /// </summary>
    /// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
    /// <param name="services">The service collection to which the services are registered.</param>
    /// <param name="jsonTypeInfo">The source-generated JSON type metadata used to deserialize <typeparamref name="TTenant"/>.</param>
    /// <param name="configure">An optional action to configure remote tenant store options.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="jsonTypeInfo"/> is <see langword="null"/>.</exception>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "JsonTypeInfo<TTenant> and Action<HttpRemoteTenantStoreOptions> are disjoint types with zero overload resolution ambiguity.")]
    public static IServiceCollection AddHttpRemoteTenantStore<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)] TTenant>(
        this IServiceCollection services,
        JsonTypeInfo<TTenant> jsonTypeInfo,
        Action<Stores.HttpRemoteTenantStoreOptions>? configure = null)
        where TTenant : class, ITenantInfo
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);

        return RegisterHttpRemoteTenantStoreCore(services, jsonTypeInfo, configure);
    }

    private static void RegisterInMemoryStoreInterfaces<TTenant>(
        IServiceCollection services,
        InMemoryTenantStore<TTenant> store)
        where TTenant : class, ITenantInfo
    {
        services.TryAddSingleton<ITenantStore<TTenant>>(store);
        services.TryAddSingleton<ITenantStore>(store);
        services.TryAddSingleton<ITenantLookupStore<TTenant>>(store);
        services.TryAddSingleton<ITenantLookupStore>(store);
    }

    private static IServiceCollection RegisterHttpRemoteTenantStoreCore<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)] TTenant>(
        IServiceCollection services,
        JsonTypeInfo<TTenant>? jsonTypeInfo,
        Action<Stores.HttpRemoteTenantStoreOptions>? configure)
        where TTenant : class, ITenantInfo
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddScoped<Stores.HttpRemoteTenantStore<TTenant>>(sp =>
        {
            var options = sp.GetService<Microsoft.Extensions.Options.IOptions<Stores.HttpRemoteTenantStoreOptions>>()
                ?? Microsoft.Extensions.Options.Options.Create(new Stores.HttpRemoteTenantStoreOptions());
            var httpClient = sp.GetService<HttpClient>() ?? _sharedDefaultHttpClient.Value;
            return new Stores.HttpRemoteTenantStore<TTenant>(httpClient, options, jsonTypeInfo, isSharedDefaultClient: ReferenceEquals(httpClient, _sharedDefaultHttpClient.Value));
        });

        services.TryAddScoped<ITenantStore<TTenant>>(static sp => sp.GetRequiredService<Stores.HttpRemoteTenantStore<TTenant>>());
        services.TryAddScoped<ITenantStore>(static sp => sp.GetRequiredService<Stores.HttpRemoteTenantStore<TTenant>>());
        services.TryAddScoped<ITenantLookupStore<TTenant>>(static sp => sp.GetRequiredService<Stores.HttpRemoteTenantStore<TTenant>>());
        services.TryAddScoped<ITenantLookupStore>(static sp => sp.GetRequiredService<Stores.HttpRemoteTenantStore<TTenant>>());

        return services;
    }
}
