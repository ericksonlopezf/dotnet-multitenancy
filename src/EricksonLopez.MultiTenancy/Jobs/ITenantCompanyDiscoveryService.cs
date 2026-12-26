// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.MultiTenancy.Jobs;

/// <summary>
/// Discovers active <see cref="TenantCompanyScope"/> targets from the platform control plane for background job fan-out.
/// </summary>
public interface ITenantCompanyDiscoveryService
{
    /// <summary>
    /// Queries all active <c>(TenantId, CompanyId)</c> scopes eligible for background job execution.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains a read-only list of active <see cref="TenantCompanyScope"/> items.</returns>
    Task<IReadOnlyList<TenantCompanyScope>> GetActiveCompaniesAsync(CancellationToken cancellationToken = default);
}
