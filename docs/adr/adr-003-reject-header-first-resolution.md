# ADR-003: REJECT — Header-First Tenant Resolution (Security Threat)

## Status
Accepted

## Date
2026-09-04

## Context
Early multi-tenancy pipelines registered `HeaderTenantResolutionStrategy` (`X-Tenant-ID`) ahead of `ClaimTenantResolutionStrategy` (JWT `tenant_id` claim) and short-circuited on the first non-empty match. Under that model, a client-supplied `X-Tenant-ID` HTTP header silently overrode an authenticated JWT claim, enabling trivial cross-tenant spoofing:

```text
JWT:    { "sub": "user-123", "tenant_id": "11111111-1111-1111-1111-111111111111" }
Header: X-Tenant-ID: 22222222-2222-2222-2222-222222222222
Result: Resolved tenant = "22222222-..." (SPOOFED!)
```

## Decision
1. **Removed from Default Pipeline:** Header-based resolution is excluded from `services.AddAspNetCoreMultiTenancy()`, which registers **`ClaimTenantResolutionStrategy` by default**. Additional transport strategies (`AddHostNameTenantStrategy()`, `AddRouteTenantStrategy()`, `AddBasePathStrategy()`) are composed explicitly by the host application.
2. **Cryptographic Shared-Secret Gateway Header:** For internal API gateway / reverse-proxy architectures where an upstream edge proxy injects `X-Tenant-ID`, applications MUST use the shared-secret overload:
   ```csharp
   services.AddInternalHeaderTenantResolution(
       expectedSharedSecret: configuration["Gateway:SharedSecret"]!,
       headerName: "X-Tenant-ID",
       secretHeaderName: "X-Gateway-Secret");
   ```
   This registers `InternalGatewayHeaderTenantResolutionStrategy`, which validates `X-Gateway-Secret` in constant time before trusting `X-Tenant-ID`. (The parameterless `AddInternalHeaderTenantResolution()` registers unverified `HeaderTenantResolutionStrategy` and must only be used in isolated local development or pre-scrubbed internal test harnesses.)
3. **Non-Short-Circuiting Conflict & Anti-Spoofing Enforcement (`ADR-008`):**
   - When two or more active strategies resolve distinct non-empty `TenantId` values on the same request, `TenantResolutionMiddleware` logs a security warning and fails closed immediately — throwing `TenantResolutionConflictException` or returning **`HTTP 409 Conflict`** Problem Details (`WriteProblemDetailsOnConflict = true`).
   - When an authenticated `ClaimsPrincipal` carries a tenant claim that mismatches the resolved tenant (or when an untrusted `Header` strategy resolves a tenant for an authenticated user lacking a matching tenant claim), `TenantResolutionMiddleware` rejects the request with **`HTTP 403 Forbidden`**.

## Why
1. Raw HTTP headers from public clients are trivially forgeable.
2. Authenticated JWT/cookie claims carry cryptographic integrity verified by ASP.NET Core authentication middleware.
3. Evaluating all registered strategies without short-circuiting guarantees that contradictory transport vectors can never silently mask one another.

## Security Impact
**Critical positive.** Eliminates header-override tenant spoofing (`THR-01` / `THR-02`).

## Performance & AOT Impact
Negligible — zero reflection, zero dynamic code generation, full Native AOT compatibility.

## Related Components
- `TenantResolutionMiddleware` (`ADR-008` fail-closed `409 Conflict` & `403 Forbidden` principal anti-spoofing)
- `InternalGatewayHeaderTenantResolutionStrategy` & `HeaderTenantResolutionStrategy`
- `AspNetCoreMultiTenancyExtensions.AddAspNetCoreMultiTenancy()`
