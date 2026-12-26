// Copyright © Erickson Lopez. MIT License.
#nullable enable
using EricksonLopez.Result;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides standardized error descriptors for multi-plane boundary enforcement and fail-closed isolation checks.
/// </summary>
public static class MultiPlaneErrors
{
    /// <summary>
    /// Indicates that an operation requires an explicit <see cref="ExecutionPlane"/>, but the context is <see cref="ExecutionPlane.Unspecified"/>.
    /// </summary>
    public static readonly Error UnspecifiedPlane =
        Error.Forbidden("MultiPlane.UnspecifiedPlane", "Execution plane is unspecified. Access requires an authenticated plane context.");

    /// <summary>
    /// Indicates that an execution plane requiring an authenticated identity was evaluated with an unauthenticated principal.
    /// </summary>
    public static readonly Error UnauthenticatedPrincipal =
        Error.Forbidden("MultiPlane.UnauthenticatedPrincipal", "Execution plane requires an authenticated principal.");

    /// <summary>
    /// Indicates that a nullable organization or principal identifier contains <see cref="System.Guid.Empty"/>.
    /// </summary>
    public static readonly Error EmptyIdentifierProhibited =
        Error.Forbidden("MultiPlane.EmptyIdentifierProhibited", "Nullable principal or organization identifiers must not contain Guid.Empty.");

    /// <summary>
    /// Indicates that a <c>BranchId</c> was supplied without an active non-empty <c>CompanyId</c>.
    /// </summary>
    public static readonly Error OrphanBranchContext =
        Error.Forbidden("MultiPlane.OrphanBranchContext", "BranchId cannot be specified without an active non-empty CompanyId in the execution context.");

    /// <summary>
    /// Indicates that a <see cref="ExecutionPlane.Control"/> context is contaminated with tenant, company, branch, or service principal identifiers.
    /// </summary>
    public static readonly Error ControlPlaneContaminated =
        Error.Forbidden("MultiPlane.ControlPlaneContaminated", "Control plane execution context must not carry tenant, company, branch, or service principal identifiers.");

    /// <summary>
    /// Indicates that a <see cref="ExecutionPlane.Bootstrap"/> context is contaminated with tenant, company, branch, user, or service principal identifiers.
    /// </summary>
    public static readonly Error BootstrapPlaneContaminated =
        Error.Forbidden("MultiPlane.BootstrapPlaneContaminated", "Bootstrap plane execution context must not carry tenant, company, branch, user, or service principal identifiers.");

    /// <summary>
    /// Indicates that <see cref="ExecutionPlane.Bootstrap"/> was invoked from a network/HTTP transport rather than an isolated background or CLI scope.
    /// </summary>
    public static readonly Error BootstrapNetworkProhibited =
        Error.Forbidden("MultiPlane.BootstrapNetworkProhibited", "Bootstrap plane execution is strictly prohibited on interactive or network request transports.");

    /// <summary>
    /// Indicates that a <see cref="ExecutionPlane.Tenant"/> context is missing a valid <see cref="TenantId"/>.
    /// </summary>
    public static readonly Error TenantContextMissing =
        Error.Forbidden("MultiPlane.TenantContextMissing", "Tenant plane execution context requires a non-empty TenantId.");

    /// <summary>
    /// Indicates that a 1:N holding company context is missing a valid <c>CompanyId</c> / <c>OrganizationUnitId</c>.
    /// </summary>
    public static readonly Error CompanyContextMissing =
        Error.Forbidden("MultiPlane.CompanyContextMissing", "Holding isolation policy requires a non-empty CompanyId in the active execution context.");

    /// <summary>
    /// Indicates that a <see cref="ExecutionPlane.Tenant"/> context carries a machine-to-machine <c>ServicePrincipalId</c>.
    /// </summary>
    public static readonly Error TenantPlaneServicePrincipalProhibited =
        Error.Forbidden("MultiPlane.TenantPlaneServicePrincipalProhibited", "Tenant plane execution context cannot carry a machine-to-machine ServicePrincipalId.");

    /// <summary>
    /// Indicates that an <see cref="ExecutionPlane.M2M"/> context is missing a required <see cref="TenantId"/> or <c>ServicePrincipalId</c>.
    /// </summary>
    public static readonly Error M2MContextIncomplete =
        Error.Forbidden("MultiPlane.M2MContextIncomplete", "M2M plane execution context requires both a non-empty TenantId and a non-empty ServicePrincipalId.");

    /// <summary>
    /// Indicates that an <see cref="ExecutionPlane.M2M"/> context carries a human <c>UserId</c>, violating principal separation.
    /// </summary>
    public static readonly Error M2MHumanUserProhibited =
        Error.Forbidden("MultiPlane.M2MHumanUserProhibited", "M2M plane execution context must not carry a human UserId.");

    /// <summary>
    /// Creates an error indicating that the active execution plane does not match the required plane.
    /// </summary>
    /// <param name="expectedPlane">The required execution plane.</param>
    /// <param name="actualPlane">The actual execution plane on the current context.</param>
    /// <returns>An <see cref="Error"/> describing the plane boundary violation.</returns>
    public static Error PlaneForbidden(ExecutionPlane expectedPlane, ExecutionPlane actualPlane) =>
        Error.Forbidden(
            "MultiPlane.PlaneForbidden",
            $"Operation requires execution plane '{expectedPlane}', but active context is '{actualPlane}'.");
}
