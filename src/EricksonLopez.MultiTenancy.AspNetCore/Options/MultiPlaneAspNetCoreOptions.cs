// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System.Collections.Generic;

namespace EricksonLopez.MultiTenancy.AspNetCore.Options;

/// <summary>
/// Configures claim mapping, untrusted transport header scrubbing, and fail-closed <see cref="ExecutionPlane"/>
/// enforcement for <see cref="MultiPlaneContextMiddleware"/> across HTTP, gRPC, and SignalR requests.
/// </summary>
public sealed class MultiPlaneAspNetCoreOptions
{
    /// <summary>
    /// Gets or sets the claim type carrying the wire <see cref="ExecutionPlane"/> (<c>CONTROL</c>, <c>TENANT</c>, <c>M2M</c>).
    /// </summary>
    /// <value>The JWT or identity claim name for the execution plane. The default value is <c>"plane"</c>.</value>
    public string PlaneClaimType { get; set; } = "plane";

    /// <summary>
    /// Gets or sets the primary claim type carrying the verified <see cref="TenantId"/> (with fallback to <c>tid</c>).
    /// </summary>
    /// <value>The primary claim type for the tenant identifier. The default value is <c>"tenant_id"</c>.</value>
    public string TenantClaimType { get; set; } = "tenant_id";

    /// <summary>
    /// Gets or sets the primary claim type carrying the verified holding company or organization unit <c>Guid</c>
    /// (with fallback to <c>cid</c> and <c>org_id</c>).
    /// </summary>
    /// <value>The primary claim type for the company identifier. The default value is <c>"company_id"</c>.</value>
    public string CompanyClaimType { get; set; } = "company_id";

    /// <summary>
    /// Gets or sets the primary claim type carrying a token-pinned branch <c>Guid</c> (with fallback to <c>bid</c>).
    /// </summary>
    /// <value>The primary claim type for the pinned branch identifier. The default value is <c>"branch_id"</c>.</value>
    public string BranchClaimType { get; set; } = "branch_id";

    /// <summary>
    /// Gets or sets the primary claim type carrying the machine-to-machine service principal <c>Guid</c>
    /// (with fallback to <c>service_principal_id</c>).
    /// </summary>
    /// <value>The primary claim type for the service principal identifier. The default value is <c>"sp_id"</c>.</value>
    public string ServicePrincipalClaimType { get; set; } = "sp_id";

    /// <summary>
    /// Gets or sets the optional transport header name used to select an authorized operational branch within a verified company.
    /// </summary>
    /// <value>The HTTP header name inspected for branch selection. The default value is <c>"X-Branch-Id"</c>.</value>
    public string BranchHeaderName { get; set; } = "X-Branch-Id";

    /// <summary>
    /// Gets or sets the list of untrusted client headers stripped unconditionally at request ingress
    /// to prevent tenant, company, user, or plane header spoofing across REST, gRPC, and SignalR pipelines.
    /// </summary>
    /// <value>
    /// A read-only list of header names removed before claim binding. The default value contains
    /// <c>X-Tenant-ID</c>, <c>X-Tenant-Id</c>, <c>X-Company-ID</c>, <c>X-Company-Id</c>,
    /// <c>X-Organization-Unit-Id</c>, <c>X-Plane</c>, <c>X-Execution-Plane</c>, <c>X-User-Id</c>, and <c>X-Service-Principal-Id</c>.
    /// </value>
    public IReadOnlyList<string> UntrustedHeadersToStrip { get; set; } =
    [
        "X-Tenant-ID",
        "X-Tenant-Id",
        "X-Company-ID",
        "X-Company-Id",
        "X-Organization-Unit-Id",
        "X-Plane",
        "X-Execution-Plane",
        "X-User-Id",
        "X-Service-Principal-Id"
    ];

    /// <summary>
    /// Gets or sets a value indicating whether authenticated <see cref="ExecutionPlane.Tenant"/> requests must carry a non-empty <c>CompanyId</c> claim.
    /// </summary>
    /// <value><see langword="true"/> to require a company identifier in the tenant plane; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool RequireCompanyInTenantPlane { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether authenticated <see cref="ExecutionPlane.M2M"/> requests must carry a non-empty <c>CompanyId</c> claim.
    /// </summary>
    /// <value><see langword="true"/> to require a company identifier in the M2M plane; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool RequireCompanyInM2MPlane { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether supplying an <c>X-Branch-Id</c> header that conflicts with a token's pinned <c>branch_id</c> claim
    /// terminates the request with HTTP 403 Forbidden rather than ignoring the header and keeping the pinned claim.
    /// </summary>
    /// <value><see langword="true"/> to reject conflicting branch headers with HTTP 403; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool RejectMismatchedPinnedBranchHeader { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether authenticated requests with contaminated <c>CONTROL</c> claims,
    /// incomplete <c>M2M</c> claims, unrecognized <c>plane</c> claims, or prohibited <c>BOOTSTRAP</c> network tokens
    /// are rejected immediately with HTTP 403 Forbidden.
    /// </summary>
    /// <value><see langword="true"/> to fail closed with HTTP 403 on invalid plane claims; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool RejectInvalidPlaneOnAuthenticatedRequests { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether resolved tenant identifiers are verified against a registered <see cref="ITenantStore"/>
    /// to reject deleted or inactive (<see cref="ITenantInfo.IsActive"/> is <see langword="false"/>) tenants with HTTP 403 Forbidden.
    /// </summary>
    /// <value><see langword="true"/> to verify active tenant status in the store; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool ValidateTenantActiveInStore { get; set; } = true;
}
