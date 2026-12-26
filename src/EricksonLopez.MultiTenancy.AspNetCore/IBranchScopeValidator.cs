// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.MultiTenancy.AspNetCore;

/// <summary>
/// Validates whether a client-requested branch identifier belongs to the caller's verified tenant and company scope
/// when the authentication token is not pinned to a single branch.
/// </summary>
public interface IBranchScopeValidator
{
    /// <summary>
    /// Determines whether <paramref name="branchId"/> is active and authorized under the caller's verified <paramref name="tenantId"/> and <paramref name="companyId"/>.
    /// </summary>
    /// <param name="tenantId">The caller's cryptographically verified tenant identifier.</param>
    /// <param name="companyId">The caller's cryptographically verified holding company identifier, if present.</param>
    /// <param name="branchId">The candidate branch identifier requested via transport header.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous check.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result is <see langword="true"/> if the branch belongs to the verified tenant/company and is active;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    ValueTask<bool> IsBranchAuthorizedAsync(
        TenantId tenantId,
        Guid? companyId,
        Guid branchId,
        CancellationToken cancellationToken = default);
}
