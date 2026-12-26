// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using EricksonLopez.MultiTenancy.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides extension methods for registering <see cref="MultiTenancyHealthCheck"/> in health check services.
/// </summary>
public static class MultiTenancyHealthCheckExtensions
{
    /// <summary>
    /// Registers a <see cref="MultiTenancyHealthCheck"/> service in the service collection idempotently.
    /// </summary>
    /// <param name="services">The service collection to which the health check is added.</param>
    /// <param name="configure">An optional action to configure health check options.</param>
    /// <returns>The specified service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddMultiTenancyHealthCheck(
        this IServiceCollection services,
        Action<MultiTenancyHealthCheckOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddTransient<MultiTenancyHealthCheck>();
        services.TryAddEnumerable(ServiceDescriptor.Transient<IHealthCheck, MultiTenancyHealthCheck>());
        if (!services.Any(static d =>
                d.ServiceType == typeof(HealthCheckRegistration)
                && d.ImplementationInstance is HealthCheckRegistration reg
                && string.Equals(reg.Name, "multitenancy", StringComparison.OrdinalIgnoreCase)))
        {
            services.AddSingleton(CreateHealthCheckRegistration());
        }

        return services;
    }

    /// <summary>
    /// Creates a <see cref="HealthCheckRegistration"/> descriptor for <see cref="MultiTenancyHealthCheck"/>
    /// suitable for registration with <c>IHealthChecksBuilder.Add</c>.
    /// </summary>
    /// <param name="name">The registration name (default: <c>multitenancy</c>).</param>
    /// <param name="failureStatus">An optional failure status override.</param>
    /// <param name="tags">Optional health check tags.</param>
    /// <returns>A configured <see cref="HealthCheckRegistration"/> instance.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/>, empty, or whitespace.</exception>
    public static HealthCheckRegistration CreateHealthCheckRegistration(
        string name = "multitenancy",
        HealthStatus? failureStatus = null,
        IEnumerable<string>? tags = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new HealthCheckRegistration(
            name,
            static sp => sp.GetService<MultiTenancyHealthCheck>()
                ?? new MultiTenancyHealthCheck(
                    sp.GetService<ITenantStore>(),
                    sp.GetService<Microsoft.Extensions.Options.IOptions<MultiTenancyHealthCheckOptions>>()),
            failureStatus,
            tags);
    }
}
