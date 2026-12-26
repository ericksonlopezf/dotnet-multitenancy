# Competitive Functional Parity Audit — EricksonLopez.MultiTenancy

> **Version:** 3.0 | **Library:** `EricksonLopez.MultiTenancy` `v3.0.0` | **Targets:** `net10.0` (`netstandard2.0` Analyzers)

---

## 1. Executive Summary

`EricksonLopez.MultiTenancy` is a pure .NET 10.0 LTS multi-tenancy architecture suite designed with a **fail-closed security, Multi-Plane / 1:N Holding isolation, Native AOT-aware, and Clean Architecture** philosophy. It enforces data-tier isolation across six relational database engines, tenant-prefixed distributed caching, isolated background job execution, and compile-time Roslyn diagnostics.

### Key Metrics

| Dimension | Score |
| :--- | :--- |
| **Core P0 Parity** | **100%** (0 P0 functional gaps) |
| **Production Ecosystem Packages** | **16 NuGet packages** (`15` runtime + `1` Roslyn analyzer) |
| **Unique Capabilities vs Alternatives** | **22 architectural differentiators** (including 5-Plane validation, 1:N Holding RLS, `ELMT001`–`ELMT004`) |
| **Explicitly Rejected Anti-Patterns (ADRs)** | **9 permanent architectural rejections** (`ADR-001`, `003`, `004`, `005`, `007`, `009`, `D01`–`D04`, `REJECT-007`) |
| **Competitive Position** | **ARCHITECTURALLY HARDENED & ENTERPRISE-READY** |

---

## 2. Scope & Evaluated Components

### Audited Ecosystem Packages (16 Packages)
1. `EricksonLopez.MultiTenancy.Abstractions`
2. `EricksonLopez.MultiTenancy` (Core Engine, Stores, Scopes, Multi-Plane & Background Job Executor)
3. `EricksonLopez.MultiTenancy.Analyzers` (`ELMT001`–`ELMT004` + CodeFixes)
4. `EricksonLopez.MultiTenancy.AspNetCore` (Ingress Middleware, Strategies, Multi-Plane HTTP, SignalR Isolation)
5. `EricksonLopez.MultiTenancy.Authentication` (Per-Tenant Authentication Options & Cookie Principal Validation)
6. `EricksonLopez.MultiTenancy.Caching` (`IDistributedCache` Tenant Key-Prefixing Decorator)
7. `EricksonLopez.MultiTenancy.Configuration` (`IConfiguration` Tenant Store)
8. `EricksonLopez.MultiTenancy.Dapper` (Explicit Tenant, Company, Branch & Multi-Plane Parameter Builders)
9. `EricksonLopez.MultiTenancy.PostgreSql` (`SET LOCAL` RLS, 1:N Organization & 5-Plane RLS, Read-Only Pipelined Batches, Role Verifier, Tenant Store)
10. `EricksonLopez.MultiTenancy.SqlServer` (`SESSION_CONTEXT` + `TenantSessionTransaction`)
11. `EricksonLopez.MultiTenancy.MySql` (`@app_tenant_id` + `MySqlTenantSessionTransaction`)
12. `EricksonLopez.MultiTenancy.MariaDb` (`@app_tenant_id` + `MariaDbTenantSessionTransaction`)
13. `EricksonLopez.MultiTenancy.Oracle` (`DBMS_SESSION.SET_IDENTIFIER` VPD + `OracleTenantSessionTransaction`)
14. `EricksonLopez.MultiTenancy.Sqlite` (`SqliteTenantConnectionFactory` DB-per-Tenant + `temp._current_tenant`)
15. `EricksonLopez.MultiTenancy.OpenTelemetry` (`TenantActivitySource`, `TenantMetrics`, Opt-in W3C Baggage)
16. `EricksonLopez.MultiTenancy.Testing` (`TestTenantContext`, `TestMultiPlaneContext`, `InMemoryTestTenantStore`, `FakeDbConnection`)

---

## 3. Comparative Analysis: `EricksonLopez.MultiTenancy` vs Alternatives

| Capability | `EricksonLopez.MultiTenancy` (`v3.0.0`) | `Finbuckle.MultiTenant` | `SaasKit` / Legacy |
| :--- | :--- | :--- | :--- |
| **Identifier Type** | Non-empty `readonly record struct TenantId` (`Guid`, UUIDv7 `TenantId.NewId()`) | `string` identifier | `string` identifier |
| **5-Plane & 1:N Holding Model** | First-class `ExecutionPlane` (`Control`, `Tenant`, `M2M`, `Bootstrap`), `ICompanyContext`, `IBranchContext`, `IOrganizationContext` | 1:1 Tenant only | 1:1 Tenant only |
| **Resolution Strategy Precedence** | Claims-first (`Claim` > verified gateway / `Host` / `Route` > dev `Header`) + principal anti-spoofing | Registration order | Registration order |
| **Resolution Conflict Detection** | **Fail-closed** (`ADR-008`: `TenantResolutionConflictException` / `HTTP 409 Conflict`) | First strategy wins (silent override) | First strategy wins |
| **Database-Tier Isolation** | PostgreSQL `SET LOCAL` RLS, SQL Server `SESSION_CONTEXT`, Oracle VPD, MySQL/MariaDB invoker-function views + triggers, SQLite DB-per-tenant | EF Core Query Filters / connection string switching | Manual connection switching |
| **Distributed Cache Isolation** | First-class `EricksonLopez.MultiTenancy.Caching` (`tenant:{id}:{key}` fail-closed `IDistributedCache` decorator) | Manual key formatting | None |
| **Native AOT & Trimming** | :white_check_mark: 13 of 15 runtime packages `IsAotCompatible=true` (`SqlServer` & `Oracle` excluded due to upstream driver reflection; `Dapper.AOT` recommended for query materialization) | :x: Partial / Reflection in dynamic filters | :x: Not supported |
| **Roslyn Compile-Time Analyzers** | :white_check_mark: `ELMT001`, `ELMT002`, `ELMT003`, `ELMT004` + automated CodeFixes | :x: None | :x: None |
| **Background Job Scoping** | :white_check_mark: `ITenantScopeFactory` & `IMultiTenantJobExecutor` (`ForEachActiveCompanyAsync` fault-isolated loops) | Manual `IServiceScope` | Manual `IServiceScope` |
| **Observability** | :white_check_mark: `TenantActivitySource`, low-cardinality `TenantMetrics`, opt-in `SetTenantBaggage` | :x: Custom wiring required | :x: None |
| **Supply Chain & Identity** | Sigstore SLSA Provenance + NuGet OIDC Trusted Publishing (`.snk` strong-naming for CLR `PublicKeyToken` compatibility) | Standard NuGet publish | Archived / Unmaintained |

---

## 4. Architectural Differentiators

1. **4-Layer Defense-in-Depth:**
   Combines explicit SQL parameterization (`WHERE tenant_id = @TenantId`), write-once scoped context (`ScopedTenantContextAccessor`), transaction-bounded database session state (`SET LOCAL` or fail-closed `DbTransaction` wrappers that sever tainted connections on reset failure), and database engine policies/views.
2. **Multi-Plane & 1:N Holding Topology:**
   Validates `Control`, `Tenant`, `M2M`, and `Bootstrap` execution planes via `MultiPlaneContextValidator` while supporting multi-company (`CompanyId`) and multi-branch (`BranchId`) hierarchies inside a single tenant boundary.
3. **Roslyn Compile-Time Guardians (`ELMT001`–`ELMT004`):**
   Flags static tenant fields (`ELMT001`), singleton/worker captive tenant dependencies (`ELMT002`), unparameterized Dapper queries (`ELMT003`), and RLS-bypassing superuser connection strings (`ELMT004`) during compilation.
4. **Fail-Closed Strategy Conflict Detection (`ADR-008`):**
   Evaluates every registered HTTP strategy without short-circuiting and immediately aborts requests containing disagreeing tenant identifiers (`HTTP 409 Conflict` / `TenantResolutionConflictException`).
