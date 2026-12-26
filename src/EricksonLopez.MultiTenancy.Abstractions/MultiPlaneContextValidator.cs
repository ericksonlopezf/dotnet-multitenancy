// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using EricksonLopez.Result;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Enforces fail-closed topological invariants across <see cref="ExecutionPlane"/> boundaries.
/// </summary>
public static class MultiPlaneContextValidator
{
    private static readonly MultiPlaneValidationOptions _defaultOptions = new();

    /// <summary>
    /// Validates that the supplied <see cref="IMultiPlaneContext"/> satisfies all structural invariants for its declared <see cref="ExecutionPlane"/>.
    /// </summary>
    /// <param name="context">The execution context to validate.</param>
    /// <param name="options">Optional Holding and Bootstrap validation rules.</param>
    /// <returns>A successful <see cref="Result.Result"/> when valid; otherwise, a fail-closed forbidden error.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    public static EricksonLopez.Result.Result Validate(
        IMultiPlaneContext context,
        MultiPlaneValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var opts = options ?? _defaultOptions;

        switch (context.Plane)
        {
            case ExecutionPlane.Unspecified:
                return MultiPlaneErrors.UnspecifiedPlane;

            case ExecutionPlane.Control:
                if (!context.TenantId.IsEmpty
                    || context.CompanyId.HasValue
                    || context.BranchId.HasValue
                    || context.ServicePrincipalId.HasValue)
                {
                    return MultiPlaneErrors.ControlPlaneContaminated;
                }

                if (context.UserId.HasValue && context.UserId.Value == Guid.Empty)
                {
                    return MultiPlaneErrors.EmptyIdentifierProhibited;
                }

                if (!context.IsAuthenticated)
                {
                    return MultiPlaneErrors.UnauthenticatedPrincipal;
                }

                return EricksonLopez.Result.Result.Success();

            case ExecutionPlane.Bootstrap:
                if (opts.RequireBackgroundForBootstrapPlane && !context.IsBackgroundExecution)
                {
                    return MultiPlaneErrors.BootstrapNetworkProhibited;
                }

                if (!context.TenantId.IsEmpty
                    || context.CompanyId.HasValue
                    || context.BranchId.HasValue
                    || context.UserId.HasValue
                    || context.ServicePrincipalId.HasValue)
                {
                    return MultiPlaneErrors.BootstrapPlaneContaminated;
                }

                return EricksonLopez.Result.Result.Success();

            case ExecutionPlane.Tenant:
                if (context.TenantId.IsEmpty)
                {
                    return MultiPlaneErrors.TenantContextMissing;
                }

                if (context.ServicePrincipalId.HasValue)
                {
                    return MultiPlaneErrors.TenantPlaneServicePrincipalProhibited;
                }

                if ((context.CompanyId.HasValue && context.CompanyId.Value == Guid.Empty)
                    || (context.BranchId.HasValue && context.BranchId.Value == Guid.Empty)
                    || (context.UserId.HasValue && context.UserId.Value == Guid.Empty))
                {
                    return MultiPlaneErrors.EmptyIdentifierProhibited;
                }

                if (opts.RequireCompanyInTenantPlane && !context.HasCompanyContext)
                {
                    return MultiPlaneErrors.CompanyContextMissing;
                }

                if (context.BranchId.HasValue && !context.HasCompanyContext)
                {
                    return MultiPlaneErrors.OrphanBranchContext;
                }

                return EricksonLopez.Result.Result.Success();

            case ExecutionPlane.M2M:
                if (!context.IsAuthenticated)
                {
                    return MultiPlaneErrors.UnauthenticatedPrincipal;
                }

                if (context.TenantId.IsEmpty
                    || !context.ServicePrincipalId.HasValue
                    || context.ServicePrincipalId.Value == Guid.Empty)
                {
                    return MultiPlaneErrors.M2MContextIncomplete;
                }

                if (context.UserId.HasValue)
                {
                    return MultiPlaneErrors.M2MHumanUserProhibited;
                }

                if ((context.CompanyId.HasValue && context.CompanyId.Value == Guid.Empty)
                    || (context.BranchId.HasValue && context.BranchId.Value == Guid.Empty))
                {
                    return MultiPlaneErrors.EmptyIdentifierProhibited;
                }

                if (opts.RequireCompanyInM2MPlane && !context.HasCompanyContext)
                {
                    return MultiPlaneErrors.CompanyContextMissing;
                }

                if (context.BranchId.HasValue && !context.HasCompanyContext)
                {
                    return MultiPlaneErrors.OrphanBranchContext;
                }

                return EricksonLopez.Result.Result.Success();

            default:
                throw new ArgumentOutOfRangeException(nameof(context), context.Plane, "Unsupported execution plane value.");
        }
    }

    /// <summary>
    /// Validates that the supplied <see cref="IMultiPlaneContext"/> matches <paramref name="expectedPlane"/> and satisfies all invariants for that plane.
    /// </summary>
    /// <param name="context">The execution context to validate.</param>
    /// <param name="expectedPlane">The required execution plane.</param>
    /// <param name="options">Optional Holding and Bootstrap validation rules.</param>
    /// <returns>A successful <see cref="Result.Result"/> when valid; otherwise, a fail-closed forbidden error.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="expectedPlane"/> is <see cref="ExecutionPlane.Unspecified"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    public static EricksonLopez.Result.Result ValidateRequiredPlane(
        IMultiPlaneContext context,
        ExecutionPlane expectedPlane,
        MultiPlaneValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (expectedPlane == ExecutionPlane.Unspecified)
        {
            throw new ArgumentException("Expected execution plane cannot be Unspecified.", nameof(expectedPlane));
        }

        if (context.Plane != expectedPlane)
        {
            return MultiPlaneErrors.PlaneForbidden(expectedPlane, context.Plane);
        }

        return Validate(context, options);
    }
}
