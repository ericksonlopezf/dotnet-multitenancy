// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.MultiTenancy.AspNetCore;

/// <summary>
/// Provides collision-proof SignalR group naming conventions and fail-closed hub caller scope validation
/// to eliminate cross-tenant and cross-company real-time broadcast leakage (<c>Clients.All</c> prohibition).
/// </summary>
public static class SignalRTenantIsolation
{
    /// <summary>
    /// Formats a deterministic SignalR group key isolated to a verified <see cref="TenantId"/>.
    /// </summary>
    /// <param name="tenantId">The non-empty tenant identifier.</param>
    /// <returns>The canonical group name (<c>tenant:{uuid}</c>).</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> is empty.</exception>
    public static string TenantGroup(TenantId tenantId)
    {
        if (tenantId.IsEmpty)
        {
            throw new ArgumentException("SignalR tenant group requires a non-empty TenantId.", nameof(tenantId));
        }

        return $"tenant:{tenantId.Value:D}";
    }

    /// <summary>
    /// Formats a deterministic SignalR group key isolated to a verified holding company / organization unit.
    /// </summary>
    /// <param name="companyId">The non-empty company identifier.</param>
    /// <returns>The canonical group name (<c>company:{uuid}</c>).</returns>
    /// <exception cref="ArgumentException"><paramref name="companyId"/> is empty.</exception>
    public static string CompanyGroup(Guid companyId)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("SignalR company group requires a non-empty CompanyId.", nameof(companyId));
        }

        return $"company:{companyId:D}";
    }

    /// <summary>
    /// Formats a deterministic SignalR group key isolated to a specific operational branch within a verified company.
    /// </summary>
    /// <param name="companyId">The non-empty company identifier.</param>
    /// <param name="branchId">The non-empty branch identifier.</param>
    /// <returns>The canonical group name (<c>company:{companyUuid}:branch:{branchUuid}</c>).</returns>
    /// <exception cref="ArgumentException"><paramref name="companyId"/> or <paramref name="branchId"/> is empty.</exception>
    public static string CompanyBranchGroup(Guid companyId, Guid branchId)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("SignalR company-branch group requires a non-empty CompanyId.", nameof(companyId));
        }

        if (branchId == Guid.Empty)
        {
            throw new ArgumentException("SignalR company-branch group requires a non-empty BranchId.", nameof(branchId));
        }

        return $"company:{companyId:D}:branch:{branchId:D}";
    }

    /// <summary>
    /// Formats a deterministic SignalR group key isolated to an authenticated user.
    /// </summary>
    /// <param name="userId">The non-empty user identifier.</param>
    /// <returns>The canonical group name (<c>user:{uuid}</c>).</returns>
    /// <exception cref="ArgumentException"><paramref name="userId"/> is empty.</exception>
    public static string UserGroup(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("SignalR user group requires a non-empty UserId.", nameof(userId));
        }

        return $"user:{userId:D}";
    }

    /// <summary>
    /// Formats a deterministic SignalR group key isolated to both a verified <see cref="TenantId"/> and an authenticated user,
    /// preventing cross-tenant user broadcast leakage for B2B principals active in multiple tenants.
    /// </summary>
    /// <param name="tenantId">The non-empty tenant identifier.</param>
    /// <param name="userId">The non-empty user identifier.</param>
    /// <returns>The canonical group name (<c>tenant:{tenantUuid}:user:{userUuid}</c>).</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> or <paramref name="userId"/> is empty.</exception>
    public static string TenantUserGroup(TenantId tenantId, Guid userId)
    {
        if (tenantId.IsEmpty)
        {
            throw new ArgumentException("SignalR tenant-user group requires a non-empty TenantId.", nameof(tenantId));
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("SignalR tenant-user group requires a non-empty UserId.", nameof(userId));
        }

        return $"tenant:{tenantId.Value:D}:user:{userId:D}";
    }

    /// <summary>
    /// Formats a deterministic SignalR group key isolated to both a verified <see cref="TenantId"/> and a holding company.
    /// </summary>
    /// <param name="tenantId">The non-empty tenant identifier.</param>
    /// <param name="companyId">The non-empty company identifier.</param>
    /// <returns>The canonical group name (<c>tenant:{tenantUuid}:company:{companyUuid}</c>).</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> or <paramref name="companyId"/> is empty.</exception>
    public static string TenantCompanyGroup(TenantId tenantId, Guid companyId)
    {
        if (tenantId.IsEmpty)
        {
            throw new ArgumentException("SignalR tenant-company group requires a non-empty TenantId.", nameof(tenantId));
        }

        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("SignalR tenant-company group requires a non-empty CompanyId.", nameof(companyId));
        }

        return $"tenant:{tenantId.Value:D}:company:{companyId:D}";
    }

    /// <summary>
    /// Formats a deterministic SignalR group key isolated to a verified <see cref="TenantId"/>, holding company, and operational branch.
    /// </summary>
    /// <param name="tenantId">The non-empty tenant identifier.</param>
    /// <param name="companyId">The non-empty company identifier.</param>
    /// <param name="branchId">The non-empty branch identifier.</param>
    /// <returns>The canonical group name (<c>tenant:{tenantUuid}:company:{companyUuid}:branch:{branchUuid}</c>).</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/>, <paramref name="companyId"/>, or <paramref name="branchId"/> is empty.</exception>
    public static string TenantCompanyBranchGroup(TenantId tenantId, Guid companyId, Guid branchId)
    {
        if (tenantId.IsEmpty)
        {
            throw new ArgumentException("SignalR tenant-company-branch group requires a non-empty TenantId.", nameof(tenantId));
        }

        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("SignalR tenant-company-branch group requires a non-empty CompanyId.", nameof(companyId));
        }

        if (branchId == Guid.Empty)
        {
            throw new ArgumentException("SignalR tenant-company-branch group requires a non-empty BranchId.", nameof(branchId));
        }

        return $"tenant:{tenantId.Value:D}:company:{companyId:D}:branch:{branchId:D}";
    }

    /// <summary>
    /// Validates fail-closed that a SignalR hub caller possesses an authenticated <see cref="ExecutionPlane.Tenant"/> context,
    /// non-empty <see cref="TenantId"/>, optional mandatory <c>CompanyId</c>, and matching branch pin if <paramref name="requestedBranchId"/> is supplied.
    /// </summary>
    /// <param name="context">The caller's active multi-plane execution context.</param>
    /// <param name="requireCompany">Whether Holding company isolation (<c>CompanyId</c>) is required.</param>
    /// <param name="requestedBranchId">An optional branch identifier requested by the hub invocation.</param>
    /// <returns>A successful <see cref="EricksonLopez.Result.Result"/> if authorized; otherwise, a fail-closed forbidden error.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public static EricksonLopez.Result.Result ValidateHubCallerScope(
        IMultiPlaneContext context,
        bool requireCompany = true,
        Guid? requestedBranchId = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.IsAuthenticated || context.Plane != ExecutionPlane.Tenant)
        {
            return MultiPlaneErrors.PlaneForbidden(ExecutionPlane.Tenant, context.Plane);
        }

        if (!context.HasTenantContext)
        {
            return MultiPlaneErrors.TenantContextMissing;
        }

        if (requireCompany && !context.HasCompanyContext)
        {
            return MultiPlaneErrors.CompanyContextMissing;
        }

        if (requestedBranchId.HasValue)
        {
            if (requestedBranchId.Value == Guid.Empty)
            {
                return Error.Validation("SignalR.InvalidBranchId", "Requested branch identifier cannot be empty.");
            }

            if (context.BranchId.HasValue && context.BranchId.Value != requestedBranchId.Value)
            {
                return Error.Forbidden(
                    "SignalR.BranchPinViolation",
                    "Caller session is pinned to a different branch and cannot join the requested branch group.");
            }
        }

        return EricksonLopez.Result.Result.Success();
    }

    /// <summary>
    /// Asynchronously validates fail-closed that a SignalR hub caller possesses an authenticated <see cref="ExecutionPlane.Tenant"/> context,
    /// non-empty <see cref="TenantId"/>, optional mandatory <c>CompanyId</c>, and verified branch authorization via token pin or
    /// <see cref="IBranchScopeValidator"/> when <paramref name="requestedBranchId"/> is supplied.
    /// </summary>
    /// <param name="context">The caller's active multi-plane execution context.</param>
    /// <param name="branchValidator">The branch scope validator consulted when <paramref name="requestedBranchId"/> is supplied on an unpinned token.</param>
    /// <param name="requireCompany">Whether Holding company isolation (<c>CompanyId</c>) is required.</param>
    /// <param name="requestedBranchId">An optional branch identifier requested by the hub invocation.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) validation operation.
    /// The result is a successful <see cref="EricksonLopez.Result.Result"/> if authorized; otherwise, a fail-closed forbidden error.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public static async ValueTask<EricksonLopez.Result.Result> ValidateHubCallerScopeAsync(
        IMultiPlaneContext context,
        IBranchScopeValidator? branchValidator,
        bool requireCompany = true,
        Guid? requestedBranchId = null,
        CancellationToken cancellationToken = default)
    {
        var baseValidation = ValidateHubCallerScope(context, requireCompany, requestedBranchId);
        if (baseValidation.IsFailure)
        {
            return baseValidation;
        }

        if (requestedBranchId.HasValue && !context.BranchId.HasValue)
        {
            if (branchValidator is null)
            {
                return Error.Forbidden(
                    "SignalR.BranchValidatorMissing",
                    "Unpinned branch subscription requires a registered IBranchScopeValidator.");
            }

            var isAuthorized = await branchValidator
                .IsBranchAuthorizedAsync(context.TenantId, context.CompanyId, requestedBranchId.Value, cancellationToken)
                .ConfigureAwait(false);

            if (!isAuthorized)
            {
                return Error.Forbidden(
                    "SignalR.BranchForbidden",
                    "Caller session is not authorized to subscribe to the requested operational branch.");
            }
        }

        return EricksonLopez.Result.Result.Success();
    }
}
