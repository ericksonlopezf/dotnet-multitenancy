// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.MultiTenancy.AspNetCore.Options;

/// <summary>
/// Configures runtime behavior for the <see cref="TenantResolutionMiddleware"/>.
/// </summary>
public sealed class TenantResolutionMiddlewareOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether tenant resolution is strictly required for incoming requests.
    /// When <see langword="true"/>, requests where the tenant cannot be resolved are rejected with HTTP 401 (Unauthorized)
    /// unless the target endpoint is decorated with <see cref="IAllowAnonymousTenantMetadata"/>.
    /// </summary>
    /// <value><see langword="true"/> to require a resolved tenant on non-anonymous endpoints; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool RequireTenant { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to terminate the request with HTTP 404 (Not Found)
    /// when a tenant identifier was resolved by a strategy but could not be found in the tenant store.
    /// </summary>
    /// <value><see langword="true"/> for fail-closed HTTP 404 rejection; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool FailOnStoreMiss { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether resolved tenants marked as inactive (<see cref="ITenantInfo.IsActive"/> is <see langword="false"/>)
    /// are immediately rejected with HTTP 403 (Forbidden) ProblemDetails unless the target endpoint is decorated with <see cref="IAllowAnonymousTenantMetadata"/>.
    /// </summary>
    /// <value><see langword="true"/> to reject inactive tenants; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool RejectInactiveTenants { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to return an RFC 7807 ProblemDetails response with
    /// HTTP 409 (Conflict) when multiple conflicting tenant resolution strategies evaluate different tenant IDs,
    /// rather than throwing an unhandled <see cref="TenantResolutionConflictException"/>.
    /// </summary>
    /// <value><see langword="true"/> to write HTTP 409 ProblemDetails; <see langword="false"/> to throw <see cref="TenantResolutionConflictException"/>. The default value is <c>false</c>.</value>
    public bool WriteProblemDetailsOnConflict { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether strategy names and internal identifiers are included
    /// in the ProblemDetails error response when a tenant resolution conflict occurs.
    /// </summary>
    /// <value><see langword="true"/> to include strategy details; <see langword="false"/> to avoid disclosing internal topology. The default value is <c>false</c>.</value>
    public bool IncludeStrategyDetailsInConflictResponse { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to validate that an authenticated principal's tenant claim matches the resolved tenant.
    /// When <see langword="true"/>, if the principal is authenticated and has a tenant claim that does not match the resolved tenant,
    /// the request is rejected with HTTP 403 (Forbidden).
    /// </summary>
    /// <value><see langword="true"/> for fail-closed claim verification; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool ValidateAuthenticatedPrincipalTenantClaim { get; set; } = true;

    /// <summary>
    /// Gets or sets the primary claim type used to identify the tenant on an authenticated principal.
    /// </summary>
    /// <value>The JWT or identity claim name for the tenant identifier. The default value is <c>"tenant_id"</c>.</value>
    public string TenantClaimType { get; set; } = "tenant_id";

    /// <summary>
    /// Gets or sets a value indicating whether principals in <see cref="SuperAdminRole"/> are permitted to override
    /// the resolved tenant via headers (for example, <c>X-Company-Id</c>) across tenants without triggering anti-spoofing 403 rejection.
    /// </summary>
    /// <value><see langword="true"/> to allow super-admin cross-tenant overrides; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool AllowSuperAdminCrossTenantOverride { get; set; } = true;

    /// <summary>
    /// Gets or sets the role name that identifies platform super-administrators authorized for cross-tenant resolution.
    /// </summary>
    /// <value>The role claim value identifying super-administrators. The default value is <c>"SuperAdmin"</c>.</value>
    public string SuperAdminRole { get; set; } = "SuperAdmin";
}
