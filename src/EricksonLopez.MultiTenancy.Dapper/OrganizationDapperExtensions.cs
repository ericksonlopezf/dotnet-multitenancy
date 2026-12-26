// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Linq;
using Dapper;

namespace EricksonLopez.MultiTenancy.Dapper;

/// <summary>
/// Provides extension methods for appending compound organization hierarchy parameters to Dapper queries.
/// </summary>
public static class OrganizationDapperExtensions
{
    /// <summary>
    /// Appends company identifier to a <see cref="DynamicParameters"/> collection when a valid non-empty company context is present.
    /// </summary>
    /// <param name="parameters">The dynamic parameters collection.</param>
    /// <param name="companyContext">The resolved company context.</param>
    /// <param name="parameterName">The SQL parameter name (default: <c>CompanyId</c>).</param>
    /// <returns>The dynamic parameters collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> or <paramref name="companyContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parameterName"/> is <see langword="null"/>, whitespace, or contains only prefix sigils.</exception>
    /// <exception cref="InvalidOperationException">A colliding company parameter already exists in <paramref name="parameters"/>.</exception>
    public static DynamicParameters WithCompany(
        this DynamicParameters parameters,
        ICompanyContext companyContext,
        string parameterName = "CompanyId")
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(companyContext);
        var cleanParamName = DapperParameterGuard.ValidateParameterName(parameterName, nameof(parameterName));

        if (companyContext.HasCompanyContext && companyContext.CompanyId.HasValue && companyContext.CompanyId.Value != Guid.Empty)
        {
            DapperParameterGuard.AddOrOverwriteExact(parameters, cleanParamName, companyContext.CompanyId.Value, reservedSnakeAlias: "company_id");
        }
        else
        {
            DapperParameterGuard.EnsureNotPrePopulated(parameters, cleanParamName, reservedSnakeAlias: "company_id");
        }

        return parameters;
    }

    /// <summary>
    /// Appends branch identifier to a <see cref="DynamicParameters"/> collection after validating branch authorization.
    /// </summary>
    /// <param name="parameters">The dynamic parameters collection.</param>
    /// <param name="branchContext">The resolved branch context.</param>
    /// <param name="parameterName">The SQL parameter name (default: <c>BranchId</c>).</param>
    /// <returns>The dynamic parameters collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> or <paramref name="branchContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parameterName"/> is <see langword="null"/>, whitespace, or contains only prefix sigils.</exception>
    /// <exception cref="InvalidOperationException"><see cref="IBranchContext.BranchId"/> is <see cref="Guid.Empty"/>, unauthorized for the current context, or collides with an existing parameter.</exception>
    public static DynamicParameters WithBranch(
        this DynamicParameters parameters,
        IBranchContext branchContext,
        string parameterName = "BranchId")
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(branchContext);
        var cleanParamName = DapperParameterGuard.ValidateParameterName(parameterName, nameof(parameterName));

        ApplyBranchParameter(parameters, branchContext, cleanParamName);
        return parameters;
    }

    /// <summary>
    /// Appends full organization hierarchy parameters (Tenant, Company, Branch) to a <see cref="DynamicParameters"/> collection.
    /// </summary>
    /// <param name="parameters">The dynamic parameters collection.</param>
    /// <param name="context">The compound organization context.</param>
    /// <param name="tenantParam">The tenant parameter name.</param>
    /// <param name="companyParam">The company parameter name.</param>
    /// <param name="branchParam">The branch parameter name.</param>
    /// <returns>The dynamic parameters collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Any parameter name is <see langword="null"/>, whitespace, or contains only prefix sigils.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in <paramref name="context"/>.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant in <paramref name="context"/> is inactive or suspended.</exception>
    /// <exception cref="InvalidOperationException">A parameter collision or unauthorized branch scope is detected.</exception>
    public static DynamicParameters WithOrganization(
        this DynamicParameters parameters,
        IOrganizationContext context,
        string tenantParam = "TenantId",
        string companyParam = "CompanyId",
        string branchParam = "BranchId")
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(context);

        var cleanTenantParam = DapperParameterGuard.ValidateParameterName(tenantParam, nameof(tenantParam));
        var cleanCompanyParam = DapperParameterGuard.ValidateParameterName(companyParam, nameof(companyParam));
        var cleanBranchParam = DapperParameterGuard.ValidateParameterName(branchParam, nameof(branchParam));

        var tenantGuid = context.RequiredTenant.Id.Value;
        DapperParameterGuard.AddOrOverwriteExact(parameters, cleanTenantParam, tenantGuid, reservedSnakeAlias: "tenant_id");

        if (context.HasCompanyContext && context.CompanyId.HasValue && context.CompanyId.Value != Guid.Empty)
        {
            DapperParameterGuard.AddOrOverwriteExact(parameters, cleanCompanyParam, context.CompanyId.Value, reservedSnakeAlias: "company_id");
        }
        else
        {
            DapperParameterGuard.EnsureNotPrePopulated(parameters, cleanCompanyParam, reservedSnakeAlias: "company_id");
        }

        ApplyBranchParameter(parameters, context, cleanBranchParam);

        return parameters;
    }

    private static void ApplyBranchParameter(
        DynamicParameters parameters,
        IBranchContext branchContext,
        string cleanBranchParam)
    {
        if (!branchContext.BranchId.HasValue)
        {
            DapperParameterGuard.EnsureNotPrePopulated(parameters, cleanBranchParam, reservedSnakeAlias: "branch_id");
            return;
        }

        var branchId = branchContext.BranchId.Value;
        if (branchId == Guid.Empty)
        {
            throw new InvalidOperationException("BranchId cannot be Guid.Empty when specified in the branch context.");
        }

        if (!branchContext.AllBranchesAllowed
            && (branchContext.AllowedBranchIds is null || !branchContext.AllowedBranchIds.Contains(branchId)))
        {
            throw new InvalidOperationException(
                $"Branch '{branchId}' is not authorized in AllowedBranchIds for the current execution context.");
        }

        DapperParameterGuard.AddOrOverwriteExact(parameters, cleanBranchParam, branchId, reservedSnakeAlias: "branch_id");
    }
}
