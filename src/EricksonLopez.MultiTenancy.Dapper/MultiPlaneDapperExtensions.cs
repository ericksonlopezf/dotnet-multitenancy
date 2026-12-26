// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Linq;
using Dapper;

namespace EricksonLopez.MultiTenancy.Dapper;

/// <summary>
/// Provides fail-closed Dapper parameterization helpers for <see cref="IMultiPlaneContext"/> and 1:N Holding <see cref="ICompanyContext"/> queries.
/// </summary>
public static class MultiPlaneDapperExtensions
{
    /// <summary>
    /// Appends a mandatory non-empty company identifier to a <see cref="DynamicParameters"/> bag, failing closed if unassigned.
    /// </summary>
    /// <param name="parameters">The target <see cref="DynamicParameters"/> bag.</param>
    /// <param name="companyContext">The active company context.</param>
    /// <param name="parameterName">The SQL parameter name (default: <c>CompanyId</c>).</param>
    /// <returns>The <paramref name="parameters"/> bag for fluent chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> or <paramref name="companyContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parameterName"/> is <see langword="null"/>, whitespace, or contains only prefix sigils.</exception>
    /// <exception cref="TenantNotFoundException"><paramref name="companyContext"/> does not contain a non-empty <see cref="ICompanyContext.CompanyId"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="parameters"/> already contains a colliding case-variant or snake_case company parameter.</exception>
    public static DynamicParameters WithRequiredCompany(
        this DynamicParameters parameters,
        ICompanyContext companyContext,
        string parameterName = "CompanyId")
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(companyContext);
        var cleanParamName = DapperParameterGuard.ValidateParameterName(parameterName, nameof(parameterName));

        if (!companyContext.HasCompanyContext || !companyContext.CompanyId.HasValue || companyContext.CompanyId.Value == Guid.Empty)
        {
            throw new TenantNotFoundException("Holding isolation requires a resolved non-empty CompanyId in the active execution context.");
        }

        DapperParameterGuard.AddOrOverwriteExact(parameters, cleanParamName, companyContext.CompanyId.Value, reservedSnakeAlias: "company_id");
        return parameters;
    }

    /// <summary>
    /// Creates a new <see cref="DynamicParameters"/> bag pre-populated with a mandatory non-empty company identifier.
    /// </summary>
    /// <param name="companyContext">The active company context.</param>
    /// <param name="parameterName">The SQL parameter name (default: <c>CompanyId</c>).</param>
    /// <returns>A new <see cref="DynamicParameters"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="companyContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parameterName"/> is <see langword="null"/>, whitespace, or contains only prefix sigils.</exception>
    /// <exception cref="TenantNotFoundException"><paramref name="companyContext"/> does not contain a non-empty <see cref="ICompanyContext.CompanyId"/>.</exception>
    public static DynamicParameters CreateCompanyParameters(
        this ICompanyContext companyContext,
        string parameterName = "CompanyId")
    {
        ArgumentNullException.ThrowIfNull(companyContext);
        var cleanParamName = DapperParameterGuard.ValidateParameterName(parameterName, nameof(parameterName));

        var parameters = new DynamicParameters();
        return parameters.WithRequiredCompany(companyContext, cleanParamName);
    }

    /// <summary>
    /// Appends multi-plane tenant, company, and optional branch identifiers from an <see cref="IMultiPlaneContext"/> to a <see cref="DynamicParameters"/> bag.
    /// </summary>
    /// <param name="parameters">The target <see cref="DynamicParameters"/> bag.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="requireCompany">If <see langword="true"/>, throws <see cref="TenantNotFoundException"/> when <see cref="ICompanyContext.CompanyId"/> is missing or empty.</param>
    /// <param name="tenantParam">The SQL parameter name for the tenant identifier (default: <c>TenantId</c>).</param>
    /// <param name="companyParam">The SQL parameter name for the company identifier (default: <c>CompanyId</c>).</param>
    /// <param name="branchParam">The SQL parameter name for the branch identifier (default: <c>BranchId</c>).</param>
    /// <returns>The <paramref name="parameters"/> bag for fluent chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Any parameter name is <see langword="null"/>, whitespace, or contains only prefix sigils.</exception>
    /// <exception cref="TenantNotFoundException">Required tenant or company identifier is missing.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates <see cref="MultiPlaneContextValidator"/> topological invariants or a parameter collision is detected.</exception>
    public static DynamicParameters WithMultiPlaneContext(
        this DynamicParameters parameters,
        IMultiPlaneContext context,
        bool requireCompany = false,
        string tenantParam = "TenantId",
        string companyParam = "CompanyId",
        string branchParam = "BranchId")
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(context);

        var cleanTenantParam = DapperParameterGuard.ValidateParameterName(tenantParam, nameof(tenantParam));
        var cleanCompanyParam = DapperParameterGuard.ValidateParameterName(companyParam, nameof(companyParam));
        var cleanBranchParam = DapperParameterGuard.ValidateParameterName(branchParam, nameof(branchParam));

        var validation = MultiPlaneContextValidator.Validate(
            context,
            new MultiPlaneValidationOptions
            {
                RequireCompanyInTenantPlane = requireCompany,
                RequireCompanyInM2MPlane = requireCompany
            });

        if (!validation.IsSuccess)
        {
            if (validation.Error.Code == MultiPlaneErrors.TenantContextMissing.Code
                || validation.Error.Code == MultiPlaneErrors.CompanyContextMissing.Code)
            {
                throw new TenantNotFoundException(validation.Error.Description);
            }

            throw new InvalidOperationException($"{validation.Error.Code}: {validation.Error.Description}");
        }

        if (context.TenantId.IsEmpty)
        {
            throw new TenantNotFoundException("Multi-plane Dapper query parameterization requires a non-empty TenantId in the active execution context.");
        }

        DapperParameterGuard.AddOrOverwriteExact(parameters, cleanTenantParam, context.TenantId.Value, reservedSnakeAlias: "tenant_id");

        if (context.HasCompanyContext)
        {
            parameters.WithRequiredCompany(context, cleanCompanyParam);
        }
        else
        {
            DapperParameterGuard.EnsureNotPrePopulated(parameters, cleanCompanyParam, reservedSnakeAlias: "company_id");
        }

        if (context.BranchId.HasValue)
        {
            if (context is IBranchContext branchContext
                && !branchContext.AllBranchesAllowed
                && (branchContext.AllowedBranchIds is null || !branchContext.AllowedBranchIds.Contains(context.BranchId.Value)))
            {
                throw new InvalidOperationException(
                    $"Branch '{context.BranchId.Value}' is not authorized in AllowedBranchIds for the current execution context.");
            }

            DapperParameterGuard.AddOrOverwriteExact(parameters, cleanBranchParam, context.BranchId.Value, reservedSnakeAlias: "branch_id");
        }
        else
        {
            DapperParameterGuard.EnsureNotPrePopulated(parameters, cleanBranchParam, reservedSnakeAlias: "branch_id");
        }

        return parameters;
    }

    /// <summary>
    /// Creates a new <see cref="DynamicParameters"/> bag pre-populated from an <see cref="IMultiPlaneContext"/>.
    /// </summary>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="requireCompany">If <see langword="true"/>, enforces non-empty <see cref="ICompanyContext.CompanyId"/>.</param>
    /// <param name="tenantParam">The SQL parameter name for the tenant identifier (default: <c>TenantId</c>).</param>
    /// <param name="companyParam">The SQL parameter name for the company identifier (default: <c>CompanyId</c>).</param>
    /// <param name="branchParam">The SQL parameter name for the branch identifier (default: <c>BranchId</c>).</param>
    /// <returns>A new <see cref="DynamicParameters"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Any parameter name is <see langword="null"/>, whitespace, or contains only prefix sigils.</exception>
    /// <exception cref="TenantNotFoundException">Required tenant or company identifier is missing.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates <see cref="MultiPlaneContextValidator"/> topological invariants or branch authorization checks.</exception>
    public static DynamicParameters CreateMultiPlaneParameters(
        this IMultiPlaneContext context,
        bool requireCompany = false,
        string tenantParam = "TenantId",
        string companyParam = "CompanyId",
        string branchParam = "BranchId")
    {
        ArgumentNullException.ThrowIfNull(context);

        var parameters = new DynamicParameters();
        return parameters.WithMultiPlaneContext(context, requireCompany, tenantParam, companyParam, branchParam);
    }
}
