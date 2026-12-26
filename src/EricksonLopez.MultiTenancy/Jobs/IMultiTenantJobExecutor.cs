// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.MultiTenancy.Jobs;

/// <summary>
/// Executes background maintenance, reconciliation, and scheduled jobs safely across isolated multi-plane scopes
/// (<see cref="ExecutionPlane.Control"/> for discovery and <see cref="ExecutionPlane.Tenant"/> per active company)
/// without leaking ambient context across iterations.
/// </summary>
public interface IMultiTenantJobExecutor
{
    /// <summary>
    /// Discovers active companies in <see cref="ExecutionPlane.Control"/> and executes <paramref name="action"/> inside
    /// a dedicated DI scope and isolated <see cref="MultiPlaneExecutionContext"/> per <see cref="TenantCompanyScope"/>.
    /// </summary>
    /// <param name="jobName">Logical background job identifier used for correlation and diagnostics.</param>
    /// <param name="action">Per-company asynchronous callback receiving the isolated scope and service provider.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the number of companies successfully processed.</returns>
    Task<int> ForEachActiveCompanyAsync(
        string jobName,
        Func<TenantCompanyScope, IServiceProvider, CancellationToken, Task> action,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes <paramref name="action"/> inside an isolated <see cref="ExecutionPlane.Control"/> background scope.
    /// </summary>
    /// <param name="jobName">Logical background job identifier.</param>
    /// <param name="action">Control-plane callback receiving the scoped <see cref="IServiceProvider"/>.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task ExecuteInControlPlaneAsync(
        string jobName,
        Func<IServiceProvider, CancellationToken, Task> action,
        CancellationToken cancellationToken = default);
}
