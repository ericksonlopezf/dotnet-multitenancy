# Architectural Decision Records (ADRs) Index

This directory contains the formal Architectural Decision Records (ADRs) and Systematic Discard Records governing the `EricksonLopez.MultiTenancy` (`v3.0.0`) ecosystem.

> **Target Frameworks:** All 15 runtime libraries target pure `.NET 10.0 LTS` (`net10.0`); `EricksonLopez.MultiTenancy.Analyzers` targets `netstandard2.0`.

---

## 1. Accepted Architectural Decisions

| ADR | Title | Status | Date | Key Decision |
| :--- | :--- | :---: | :---: | :--- |
| **[ADR-001](adr-001-remove-entityframeworkcore-package.md)** | Remove EntityFrameworkCore Package | **Accepted** | 2026-08-21 | Removed EF Core package to support Native AOT and enforce database RLS over application filters. |
| **[ADR-002](adr-002-redesign-async-local-accessor.md)** | Redesign AsyncLocal Tenant Context Accessor | **Accepted** | 2026-09-04 | Replaced Singleton mutable `AsyncLocal` accessor with DI-scoped write-once `ScopedTenantContextAccessor` (paired with controlled parent-linked lexical `ScopeNode` scopes for background/multi-plane execution). |
| **[ADR-003](adr-003-reject-header-first-resolution.md)** | Reject Header-First Tenant Resolution | **Accepted** | 2026-09-04 | Removed unverified header resolution from defaults; enforced claims precedence and shared-secret gateway verification. |
| **[ADR-004](adr-004-reject-null-tenantid-bypass.md)** | Reject Null/Empty TenantId Platform Bypass | **Accepted** | 2026-08-21 | Banned null/empty IDs as bypass mechanisms; cross-tenant operations require explicit `ExecutionPlane.Control` / `IPlatformAdminContext` with audit attribution. |
| **[ADR-005](adr-005-reject-automatic-global-tenant-filters.md)** | Reject Automatic Global Tenant Filters | **Accepted** | 2026-08-21 | Mandated explicit SQL parameterization combined with database-level RLS / policies. |
| **[ADR-006](adr-006-scope-database-per-tenant-not-core.md)** | Scope Database-Per-Tenant Not a Core Feature | **Accepted** | 2026-08-21 | Kept Core engine focused on logical context & shared-DB RLS, isolating physical DB-per-tenant routing in dialect adapters (e.g., `EricksonLopez.MultiTenancy.Sqlite`). |
| **[ADR-007](adr-007-reject-implicit-tenant-sql-rewriting.md)** | Reject Implicit Tenant SQL Rewriting | **Accepted** | 2026-08-21 | Banned runtime SQL parsing and rewriting to preserve zero-allocation hot paths and auditable SQL. |
| **[ADR-008](adr-008-adopt-fail-closed-tenant-resolution-conflict-detection.md)** | Adopt Fail-Closed Resolution Conflict Detection | **Accepted** | 2026-08-21 | Mandated that disagreeing strategy resolutions fail closed immediately with `TenantResolutionConflictException` or **HTTP 409 Conflict**. |
| **[ADR-009](adr-009-reject-set-session-rls.md)** | Reject SET SESSION for Row Level Security | **Accepted** | 2026-08-21 | Banned unreset session-level `SET`; enforced transaction-scoped `SET LOCAL` (PostgreSQL) and fail-closed reset transaction wrappers. |
| **[ADR-010](adr-010-per-tenant-service-provider-isolation.md)** | Per-Tenant Service Provider Isolation | **Accepted** | 2026-08-27 | Immutable root container; isolated scoped resolution and `TenantOptionsCache` per tenant request. |
| **[ADR-011](adr-011-native-aot-and-trimming-invariants.md)** | Native AOT and Trimming Invariants | **Accepted** | 2026-09-04 | Enforced `IsAotCompatible=true` across 13/15 runtime packages (`SqlServer` & `Oracle` documented as upstream driver exclusions) with CI AOT smoke tests. |
| **[ADR-012](adr-012-observability-tenant-enrichment.md)** | Observability & OpenTelemetry Tenant Enrichment | **Accepted** | 2026-09-04 | Standardized `tenant.*` span tags, low-cardinality `tenant.resolution.*` metrics, and explicit opt-in W3C `SetTenantBaggage`. |

---

## 2. Systematic Discard Records (Rejected Non-Goals)

| Record | Title | Status | Date | Rationale |
| :--- | :--- | :---: | :---: | :--- |
| **[ADR-D01](adr-d01-no-dynamic-sql-string-rewriting.md)** | Rejection of Dynamic SQL Text Rewriting | **Rejected** | 2026-08-27 | Avoids SQL injection vectors, string allocations, and parser fragility. |
| **[ADR-D02](adr-d02-no-unbounded-in-memory-tenant-caching.md)** | Rejection of Unbounded In-Memory Tenant Caching | **Rejected** | 2026-08-27 | Prevents memory exhaustion (OOM) and stale tenant security invariants. |
| **[ADR-D03](adr-d03-no-ambient-thread-static-state.md)** | Rejection of Ambient ThreadStatic State | **Rejected** | 2026-08-27 | Avoids context loss across `await` continuations and thread-pool concurrency leaks. |
| **[ADR-D04](adr-d04-no-permissive-cross-tenant-fallback.md)** | Rejection of Permissive Cross-Tenant Fallback | **Rejected** | 2026-08-27 | Rejects fallback to a 'default' tenant upon resolution failure to prevent privilege escalation. |
| **[REJECT-007](reject-007-tenant-id-implicit-threading-async-local-mutation.md)** | Reject Unscoped Mutable AsyncLocal Threading | **Rejected** | 2026-09-04 | Prohibits arbitrary static `AsyncLocal` setters; background/multi-plane work must use `ITenantScopeFactory` or lexical `IDisposable` `ScopeNode` scopes. |
