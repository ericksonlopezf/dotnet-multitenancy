# Architectural Boundary Specification: EricksonLopez.MultiTenancy

> **Note:** This file is a concise boundary contract for `v3.0.0`. The full architectural blueprint, dependency Mermaid graph, and lifecycle sequence diagrams are maintained in [`architecture.md`](architecture.md).

## 1. Purpose & Scope

`EricksonLopez.MultiTenancy` (`v3.0.0`) defines the foundational contracts, primitives, and defense-in-depth enforcement mechanisms across **16 production packages** targeting pure `net10.0` (`netstandard2.0` for `Analyzers`), guaranteeing fail-closed tenant resolution, 5-plane anti-contamination, 1:N holding isolation, and database-tier boundary safety.

---

## 2. Layered Responsibilities & Exact Project Boundaries

| Layer | Package(s) | Primary Responsibilities | Allowed Project & NuGet Dependencies | Forbidden Dependencies |
| :--- | :--- | :--- | :--- | :--- |
| **L0: Contracts** | `EricksonLopez.MultiTenancy.Abstractions` | `TenantId`, `ITenantInfo`, `ITenantContext`, `IMultiPlaneContext`, `ExecutionPlane`, `ICompanyContext`, `IBranchContext`, `IOrganizationContext`, `ITenantScope`, `ITenantStore`, `FeatureFlag`, `TenantErrors`, `MultiPlaneErrors` | .NET BCL, `EricksonLopez.Result` | Database SDKs, ASP.NET Core, `Core` |
| **L1: Core Engine** | `EricksonLopez.MultiTenancy` | `ScopedTenantContextAccessor`, `DefaultTenantScopeFactory`, `MultiPlaneExecutionContext`, `AmbientMultiPlaneContextAccessor`, `MultiTenantJobExecutor`, `InMemoryTenantStore`, `CachedTenantStore`, `HttpRemoteTenantStore`, health checks | `Abstractions`, `Microsoft.Extensions.*` | Database drivers, ASP.NET Core |
| **L2: Analyzers** | `EricksonLopez.MultiTenancy.Analyzers` | Standalone Roslyn analyzers & CodeFixes `ELMT001`, `ELMT002`, `ELMT003`, `ELMT004` | `Microsoft.CodeAnalysis.CSharp` (`netstandard2.0`, 0 `ProjectReference`s) | All runtime dependencies |
| **L3: Web & Auth** | `EricksonLopez.MultiTenancy.AspNetCore`, `EricksonLopez.MultiTenancy.Authentication` | `TenantResolutionMiddleware`, `MultiPlaneContextMiddleware`, strategies, endpoint filters, `SignalRTenantIsolation`, `TenantOptionsCache`, per-tenant auth & cookie events | `AspNetCore` -> `Abstractions` + `Core` + `Microsoft.AspNetCore.App`; `Authentication` -> `AspNetCore` | Concrete database drivers |
| **L3: Caching & Config** | `EricksonLopez.MultiTenancy.Caching`, `EricksonLopez.MultiTenancy.Configuration` | `TenantDistributedCacheDecorator` (`IDistributedCache` key partitioning); `ConfigurationTenantStore` (`IConfiguration` catalog) | `Abstractions`, `Microsoft.Extensions.Caching.Abstractions` / `Microsoft.Extensions.Configuration` | `Core`, ASP.NET Core, DB drivers |
| **L4: Data Parameters** | `EricksonLopez.MultiTenancy.Dapper` | Explicit parameter builders (`WithTenant`, `CreateTenantParameters`, `WithOrganization`, `CreateMultiPlaneParameters`) | `Abstractions`, `Dapper` | Concrete DB drivers |
| **L5: DB Dialects** | `PostgreSql`, `SqlServer`, `MySql`, `MariaDb`, `Oracle`, `Sqlite` | Engine-specific `SET LOCAL`, `SESSION_CONTEXT`, VPD, MySQL/MariaDB session variables, `SqliteTenantConnectionFactory`, `PostgreSqlTenantStore` | `Abstractions`, concrete DB SDK, `Dapper` (NuGet) | `EricksonLopez.MultiTenancy.Dapper`, `Core`, ASP.NET Core |
| **L6: Telemetry** | `EricksonLopez.MultiTenancy.OpenTelemetry` | Distributed tracing (`TenantActivitySource`), metrics (`TenantMetrics`), opt-in W3C Baggage (`SetTenantBaggage`) | `Abstractions`, `OpenTelemetry.Api` | `Core`, database drivers, ASP.NET Core |
| **L7: Testing** | `EricksonLopez.MultiTenancy.Testing` | `FakeTenantStore`, `FakeTenantResolutionStrategy`, `TenantContextBuilder`, `MultiPlaneContextBuilder`, `TestTenantContext`, `TestMultiPlaneContext`, `FakeDbConnection` | `Abstractions`, .NET BCL | `Core`, ASP.NET Core, concrete DB drivers |

---

## 3. Core Architectural Invariants

1. **Write-Once Scoped & Deterministic Lexical Lifecycles:** `ITenantContextAccessor` (`ScopedTenantContextAccessor`) is write-once per DI scope; lexical background/multi-plane scopes restore state deterministically on `Dispose` / `DisposeAsync` (`ADR-002`, `REJECT-007`).
2. **Claims-First Precedence & Fail-Closed Conflict Detection:** Authenticated claims supersede untrusted headers/routes. Disagreeing strategies fail closed with `TenantResolutionConflictException` or `HTTP 409 Conflict` (`ADR-003`, `ADR-008`).
3. **Transaction & Wrapper-Bounded Database Isolation:** Database session context uses engine-native `SET LOCAL` (PostgreSQL) or fail-closed `DbTransaction` wrappers (`SqlServer`, `Oracle`, `MySQL`, `MariaDB`, `SQLite`) that clear state on disposal and sever tainted sockets on reset failure (`ADR-009`).
4. **Explicit SQL Parameterization & Compile-Time Verification:** Queries explicitly parameterize tenant boundaries (`WHERE tenant_id = @TenantId`), verified by Roslyn rules `ELMT001`–`ELMT004` (`ADR-007`).
5. **Honest Native AOT & Trimming Contracts (`ADR-011`):** 13 of 15 runtime packages enforce `<IsAotCompatible>true</IsAotCompatible>`; `SqlServer` and `Oracle` explicitly declare `<IsAotCompatible>false</IsAotCompatible>` due to upstream driver reflection.
