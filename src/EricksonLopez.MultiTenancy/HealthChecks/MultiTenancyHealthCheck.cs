// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.HealthChecks;

/// <summary>
/// Provides a health check that verifies multi-tenant resolution readiness and tenant store availability.
/// </summary>
public sealed class MultiTenancyHealthCheck : IHealthCheck
{
    private readonly ITenantStore? _tenantStore;
    private readonly MultiTenancyHealthCheckOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="MultiTenancyHealthCheck"/> class.
    /// </summary>
    /// <param name="tenantStore">The optional tenant store instance to check.</param>
    /// <param name="options">The optional health check configuration options.</param>
    public MultiTenancyHealthCheck(
        ITenantStore? tenantStore = null,
        IOptions<MultiTenancyHealthCheckOptions>? options = null)
    {
        _tenantStore = tenantStore;
        _options = options?.Value ?? new MultiTenancyHealthCheckOptions();
    }

    /// <summary>
    /// Evaluates the availability of the registered <see cref="ITenantStore"/> and optional store probe.
    /// </summary>
    /// <param name="context">The health check execution context.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests during the asynchronous operation.</param>
    /// <returns>
    /// A <see cref="Task{TResult}"/> representing the asynchronous health check operation.
    /// The task result contains a <see cref="HealthCheckResult"/> reflecting healthy, degraded, or configured failure status.
    /// </returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled before or during the check.</exception>
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var data = _options.IncludeDiagnosticData
            ? new Dictionary<string, object>
            {
                ["store_registered"] = _tenantStore is not null,
                ["store_type"] = _tenantStore?.GetType().Name ?? "None",
                ["supports_lookup"] = _tenantStore is ITenantLookupStore
            }
            : null;

        if (_tenantStore is null)
        {
            return new HealthCheckResult(
                _options.FailureStatus,
                description: "Tenant store is not registered in the service provider.",
                data: data);
        }

        if (_options.StoreProbe is not null)
        {
            try
            {
                var probeSuccess = await _options.StoreProbe(_tenantStore, cancellationToken).ConfigureAwait(false);
                if (!probeSuccess)
                {
                    return HealthCheckResult.Degraded(
                        description: "Tenant store probe check failed.",
                        data: data);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Unhealthy(
                    description: _options.IncludeDiagnosticData
                        ? $"Tenant store probe threw an exception: {ex.Message}"
                        : "Tenant store probe threw an exception.",
                    exception: _options.IncludeDiagnosticData ? ex : null,
                    data: data);
            }
        }

        return HealthCheckResult.Healthy(
            description: "Multi-tenancy subsystem and tenant store are active and ready.",
            data: data);
    }
}
