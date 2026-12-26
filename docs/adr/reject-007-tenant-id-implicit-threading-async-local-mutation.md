# Architectural Decision Record: REJECT-007

## Status
Rejected (Permanent Architectural Invariant)

## Date
2026-09-04

## Rejection of Unscoped Mutable `AsyncLocal` Tenant Contexts Across Unbound Threads

### Context
Proposals were considered to expose a globally mutable `AsyncLocal<TenantId>` / `AsyncLocal<ITenantContext>` property setter so background worker tasks and fire-and-forget threads could mutate ambient tenant state without explicit scoped lifetime boundaries.

### Decision
**Permanently rejected.** Arbitrary, unscoped `AsyncLocal` mutation (`AmbientContext.Current = tenantId`) is prohibited across the ecosystem:
1. Request and background DI service resolution relies on `Scoped` write-once `ScopedTenantContextAccessor` (`ADR-002`) created per HTTP request or via `ITenantScopeFactory.CreateScope(...)` / `IMultiTenantJobExecutor`.
2. Where lexical async-flow propagation is required for non-HTTP background scopes (`AmbientTenantContextHolder`) or 5-Plane execution (`AmbientMultiPlaneContextAccessor`), `Current` is strictly **read-only** and transitions are permitted exclusively through lexical `IDisposable` parent-linked `ScopeNode` frames (`SetCurrentScoped` / `BeginScope`) that deterministically prune disposed frames even when scopes dispose out of order.

### Consequences
- Zero arbitrary ambient tenant mutation or cross-request `AsyncLocal` contamination.
- Deterministic lexical teardown for background jobs and multi-plane scopes.
