// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.MultiTenancy.Jobs;

/// <summary>
/// Provides the default implementation of <see cref="IMultiTenantJobExecutor"/> establishing deterministic per-iteration DI,
/// <see cref="ITenantContextAccessor"/>, <see cref="AmbientTenantContextHolder"/>, and
/// <see cref="IMultiPlaneContextAccessor"/> scopes with fault isolation across tenants and companies.
/// </summary>
public sealed class MultiTenantJobExecutor : IMultiTenantJobExecutor
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMultiPlaneContextAccessor _contextAccessor;
    private readonly Action<string, TenantCompanyScope, Exception>? _onCompanyFailure;

    /// <summary>
    /// Initializes a new instance of the <see cref="MultiTenantJobExecutor"/> class.
    /// </summary>
    /// <param name="scopeFactory">The root DI service scope factory.</param>
    /// <param name="contextAccessor">The ambient multi-plane execution context accessor.</param>
    /// <param name="onCompanyFailure">Optional observer invoked when an individual company iteration throws a non-cancellation exception.</param>
    /// <exception cref="ArgumentNullException"><paramref name="scopeFactory"/> or <paramref name="contextAccessor"/> is <see langword="null"/>.</exception>
    public MultiTenantJobExecutor(
        IServiceScopeFactory scopeFactory,
        IMultiPlaneContextAccessor contextAccessor,
        Action<string, TenantCompanyScope, Exception>? onCompanyFailure = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _contextAccessor = contextAccessor ?? throw new ArgumentNullException(nameof(contextAccessor));
        _onCompanyFailure = onCompanyFailure;
    }

    /// <inheritdoc />
    public async Task<int> ForEachActiveCompanyAsync(
        string jobName,
        Func<TenantCompanyScope, IServiceProvider, CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jobName))
        {
            throw new ArgumentException("Job name cannot be null or whitespace.", nameof(jobName));
        }

        ArgumentNullException.ThrowIfNull(action);

        IReadOnlyList<TenantCompanyScope>? scopes = null;
        await ExecuteInControlPlaneAsync(
            $"{jobName}:discovery",
            async (sp, ct) =>
            {
                var discovery = sp.GetRequiredService<ITenantCompanyDiscoveryService>();
                scopes = await discovery.GetActiveCompaniesAsync(ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        if (scopes is null || scopes.Count == 0)
        {
            return 0;
        }

        var succeeded = 0;
        for (var i = 0; i < scopes.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = scopes[i];
            var priorActivity = Activity.Current;

            try
            {
                var correlationId = $"{jobName}:{target.CompanyId:N}";
                var tenantPlaneContext = MultiPlaneExecutionContext.ForHoldingCompany(
                    target.TenantId,
                    target.CompanyId,
                    correlationId: correlationId,
                    isAuthenticated: true,
                    isBackgroundExecution: true);

                await using var serviceScope = _scopeFactory.CreateAsyncScope();
                var sp = serviceScope.ServiceProvider;

                ITenantInfo tenantInfo;
                var tenantStore = sp.GetService<ITenantStore>();
                if (tenantStore is not null)
                {
                    var storeResult = await tenantStore.GetTenantAsync(target.TenantId, cancellationToken).ConfigureAwait(false);
                    if (storeResult.IsFailure)
                    {
                        throw new TenantNotFoundException(
                            $"Tenant '{target.TenantId}' could not be resolved for background job '{jobName}': {storeResult.Error.Description}");
                    }

                    if (!storeResult.Value.IsActive)
                    {
                        throw new TenantInactiveException(target.TenantId);
                    }

                    tenantInfo = storeResult.Value;
                }
                else
                {
                    tenantInfo = new TenantInfo(target.TenantId, target.TenantId.ToString(), isActive: true);
                }

                var tenantContext = TenantContext.Create(tenantInfo, TenantResolutionSource.BackgroundJob);
                var tenantContextAccessor = sp.GetService<ITenantContextAccessor>();
                if (tenantContextAccessor is not null)
                {
                    tenantContextAccessor.TenantContext = tenantContext;
                }

                using var ambientTenantScope = AmbientTenantContextHolder.SetCurrentScoped(tenantContext);
                var planeAccessor = sp.GetService<IMultiPlaneContextAccessor>() ?? _contextAccessor;
                using var planeScope = planeAccessor.BeginScope(tenantPlaneContext);

                await action(target, sp, cancellationToken).ConfigureAwait(false);
                succeeded++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                try
                {
                    _onCompanyFailure?.Invoke(jobName, target, ex);
                }
                catch
                {
                    // Observer faults must never abort remaining isolated tenant/company iterations.
                }
            }
            finally
            {
                Activity.Current = priorActivity;
            }
        }

        return succeeded;
    }

    /// <inheritdoc />
    public async Task ExecuteInControlPlaneAsync(
        string jobName,
        Func<IServiceProvider, CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jobName))
        {
            throw new ArgumentException("Job name cannot be null or whitespace.", nameof(jobName));
        }

        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();

        var controlContext = MultiPlaneExecutionContext.ForControlPlane(
            correlationId: $"{jobName}:control",
            isAuthenticated: true,
            isBackgroundExecution: true);

        var priorActivity = Activity.Current;
        try
        {
            await using var serviceScope = _scopeFactory.CreateAsyncScope();
            var sp = serviceScope.ServiceProvider;
            using var ambientScrub = AmbientTenantContextHolder.SetCurrentScoped(null);
            var planeAccessor = sp.GetService<IMultiPlaneContextAccessor>() ?? _contextAccessor;
            using var planeScope = planeAccessor.BeginScope(controlContext);
            await action(sp, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Activity.Current = priorActivity;
        }
    }
}
