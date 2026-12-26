# System Architecture — EricksonLopez.MultiTenancy

> **Status:** Active (`v3.0.0`)  
> **Target Frameworks:** `net10.0` | Analyzers: `netstandard2.0`  
> **Compilation Model:** Native AOT & Trimming Engineered (13/15 runtime packages `IsAotCompatible=true`; `Dapper` & `PostgreSql` `Partial` under `EX-AOT-PARTIAL` when calling Dapper `Reflection.Emit` methods; `SqlServer` & `Oracle` `IsAotCompatible=false`)

---

## 1. System Overview

`EricksonLopez.MultiTenancy` (`v3.0.0`) is a 16-package C# library ecosystem designed to establish, propagate, validate, and enforce tenant, 1:N holding (`Company` / `Branch`), and 5-Plane (`Control`, `Tenant`, `M2M`, `Bootstrap`) boundaries in modern .NET applications.

It provides a fail-closed, explicit, and verifiable execution chain from HTTP/SignalR/background ingress down to distributed cache partitioning (`IDistributedCache`) and database-level isolation across six relational engines.

### Architectural Boundaries
- **What it OWNS:** Tenant identity primitives (`TenantId`), 5-plane execution topology (`ExecutionPlane`, `IMultiPlaneContext`, `MultiPlaneContextValidator`), 1:N holding hierarchy contracts (`ICompanyContext`, `IBranchContext`, `IOrganizationContext`), HTTP & SignalR resolution pipelines, write-once scoped context accessors (`ScopedTenantContextAccessor`), isolated background scope factories & holding job executors (`ITenantScopeFactory`, `MultiTenantJobExecutor`), distributed cache key prefixing (`TenantDistributedCacheDecorator`), Dapper parameter builders, database session context wrappers, OpenTelemetry instrumentation, and Roslyn compile-time analyzers (`ELMT001`–`ELMT004`).
- **What it DELEGATES:** User token issuance/authentication (ASP.NET Core Authentication / OpenID Connect), RBAC/ABAC policy evaluation (ASP.NET Core Authorization), schema migrations, and message broker transport.
- **What it REJECTS:** Implicit runtime SQL query rewriting (`ADR-007`, `ADR-D01`), Entity Framework Core reflection filters (`ADR-001`, `ADR-005`), header-first override of authenticated claims (`ADR-003`), null/empty `TenantId` security bypasses (`ADR-004`, `ADR-D04`), session-level `SET` without transaction/wrapper reset (`ADR-009`), and **unscoped mutable static ambient state** (`ADR-002`, `ADR-D03`, `REJECT-007`).

> [!NOTE]
> **Scoped DI vs. Controlled Lexical `AsyncLocal` Scopes (`ADR-002` & `REJECT-007`):**  
> Primary request state lives in `ScopedTenantContextAccessor` (`ServiceLifetime.Scoped`, write-once per DI scope). Where non-HTTP background scopes (`AmbientTenantContextHolder` via `DefaultTenantScopeFactory`) or multi-plane lexical scopes (`AmbientMultiPlaneContextAccessor`) propagate context across async continuations, they forbid arbitrary global mutation (`Current` has no public setter) and enforce **parent-linked `ScopeNode` lexical `IDisposable` scopes** that deterministically prune disposed nodes — even under out-of-order disposal or orphaned child tasks.

---

## 2. 4-Layer Defense-in-Depth Model

To prevent single-point isolation failures, `EricksonLopez.MultiTenancy` organizes tenant enforcement into four complementary layers:

```mermaid
flowchart TD
    subgraph Layer1["Layer 1: Application & Compile-Time Layer"]
        L1_App["Explicit SQL Parameters (WHERE tenant_id = @TenantId)\nGuarded by Roslyn Analyzers ELMT001-ELMT004"]
    end

    subgraph Layer2["Layer 2: DI & Infrastructure Layer"]
        L2_Accessor["Write-Once Scoped Accessor & 5-Plane Validator\nITenantContext / IMultiPlaneContext"]
        L2_Cache["Distributed Cache Key Partitioning\nTenantDistributedCacheDecorator (t:{tenantId:N}:{key})"]
    end

    subgraph Layer3["Layer 3: Transaction-Scoped Session Context"]
        L3_Txn["Atomic SET LOCAL app.current_tenant_id (PostgreSQL)\nor Fail-Closed Reset DbTransaction Wrappers"]
    end

    subgraph Layer4["Layer 4: Database Engine Enforcement"]
        L4_RLS["PostgreSQL FORCE ROW LEVEL SECURITY / SQL Server SECURITY POLICY\nOracle VPD / MySQL-MariaDB Invoker Views + Triggers / SQLite File"]
    end

    Layer1 --> Layer2
    Layer2 --> Layer3
    Layer3 --> Layer4
```

---

## 3. Authoritative Package Dependency Graph (All 16 Packages)

Every arrow below reflects an actual `<ProjectReference>` in `src/*/*.csproj`:

```mermaid
graph TD
    Abstractions["EricksonLopez.MultiTenancy.Abstractions\n(Pure Contracts, TenantId, 1:N & 5-Plane Model)"]
    
    Core["EricksonLopez.MultiTenancy\n(Core Engine, Stores, Scope Factory & Job Executor)"]
    Analyzers["EricksonLopez.MultiTenancy.Analyzers\n(Standalone netstandard2.0 Roslyn Rules ELMT001-ELMT004)"]
    AspNetCore["EricksonLopez.MultiTenancy.AspNetCore\n(Middleware, Strategies, Multi-Plane HTTP & SignalR)"]
    Authentication["EricksonLopez.MultiTenancy.Authentication\n(Per-Tenant Auth Options & Cookie Events)"]
    Caching["EricksonLopez.MultiTenancy.Caching\n(IDistributedCache Tenant Decorator)"]
    Configuration["EricksonLopez.MultiTenancy.Configuration\n(IConfiguration Tenant Store)"]
    Dapper["EricksonLopez.MultiTenancy.Dapper\n(Explicit Tenant, Org & Multi-Plane Parameters)"]
    OpenTelemetry["EricksonLopez.MultiTenancy.OpenTelemetry\n(ActivitySource, Metrics & Opt-In Baggage)"]
    Testing["EricksonLopez.MultiTenancy.Testing\n(Fakes, Builders & In-Memory ADO.NET)"]
    
    PostgreSql["EricksonLopez.MultiTenancy.PostgreSql\n(PostgreSQL SET LOCAL RLS, Batches & Store)"]
    SqlServer["EricksonLopez.MultiTenancy.SqlServer\n(SQL Server SESSION_CONTEXT)"]
    MySql["EricksonLopez.MultiTenancy.MySql\n(MySQL Session Variables)"]
    MariaDb["EricksonLopez.MultiTenancy.MariaDb\n(MariaDB Session Variables)"]
    Oracle["EricksonLopez.MultiTenancy.Oracle\n(Oracle VPD Identifier)"]
    Sqlite["EricksonLopez.MultiTenancy.Sqlite\n(SQLite DB-Per-Tenant & Temp Table)"]

    Core --> Abstractions
    AspNetCore --> Core
    AspNetCore --> Abstractions
    Authentication --> AspNetCore
    Caching --> Abstractions
    Configuration --> Abstractions
    Dapper --> Abstractions
    OpenTelemetry --> Abstractions
    Testing --> Abstractions

    PostgreSql --> Abstractions
    SqlServer --> Abstractions
    MySql --> Abstractions
    MariaDb --> Abstractions
    Oracle --> Abstractions
    Sqlite --> Abstractions
```

> [!IMPORTANT]
> - `EricksonLopez.MultiTenancy.Analyzers` has **zero** `ProjectReference`s; it inspects consumer compilations solely via Roslyn semantic symbols (`netstandard2.0`).
> - The six relational dialect packages (`PostgreSql`, `SqlServer`, `MySql`, `MariaDb`, `Oracle`, `Sqlite`) reference `EricksonLopez.MultiTenancy.Abstractions` and their respective database drivers — they **do not** reference `EricksonLopez.MultiTenancy.Dapper`.

---

## 4. Request Resolution Lifecycle

Every incoming HTTP request traverses an orchestrated, non-short-circuiting resolution pipeline:

```mermaid
sequenceDiagram
    autonumber
    actor Client as HTTP Client
    participant MW as TenantResolutionMiddleware
    participant Strat as Resolution Strategies
    participant Store as ITenantStore
    participant Acc as ScopedTenantContextAccessor
    participant Endpoint as Minimal API / Controller

    Client->>MW: HTTP Request
    MW->>Strat: Evaluate All Strategies (Claim, Host, Route, BasePath, Header)
    Strat-->>MW: Candidate TenantIds
    
    alt Strategy Conflict Detected (ADR-008)
        MW-->>Client: HTTP 409 Conflict / TenantResolutionConflictException
    else Principal Claim Spoofing Mismatch
        MW-->>Client: HTTP 403 Forbidden
    else Single Valid TenantId
        MW->>Store: GetTenantAsync(tenantId)
        Store-->>MW: Result of ITenantInfo
        alt Store Miss / Inactive Tenant
            MW-->>Client: HTTP 404 Not Found / HTTP 403 Forbidden
        else Active Tenant
            MW->>Acc: Set TenantContext (Atomic Write-Once)
            MW->>Endpoint: Next(HttpContext)
            Endpoint-->>Client: HTTP 200 OK Response
        end
    end
```

---

## 5. End-to-End 5-Plane Execution & Error Decision Flows

```mermaid
flowchart LR
    S1["1. Ingress & Strategy Evaluation"] --> S2["2. Plane Binding & Guard"]
    S2 --> S3["3. Cache & Dapper Binding"]
    S3 --> S4["4. Transaction RLS / VPD"]
    S4 --> S5["5. OTel Trace & Metrics"]
    S5 --> S6["6. Reset & Connection Return"]
```

```mermaid
stateDiagram-v2
    [*] --> Unresolved : New Request / Job Scope
    Unresolved --> Conflicted : Distinct Non-Empty TenantIds
    Unresolved --> Resolved : Valid Active Tenant & Plane
    Resolved --> ClosedPoolClean : Commit / Rollback & Reset
    Resolved --> SeveredConnection : Reset Command Failed
    Conflicted --> [*] : HTTP 409 / TenantResolutionConflictException
    ClosedPoolClean --> [*] : Returned to ADO.NET Pool
    SeveredConnection --> [*] : Physical Socket Closed
```

---

## 6. Dependency Injection Lifetimes

| Service | Lifetime | Rationale |
| :--- | :---: | :--- |
| `ITenantContextAccessor` (`ScopedTenantContextAccessor`) | **Scoped** | Bound to one HTTP request or background DI scope; atomic write-once prevents cross-request bleed. |
| `ITenantContext` / `ITenantContext<TTenant>` | **Scoped** | Resolved from `ITenantContextAccessor` (`TenantContext.Empty` when anonymous/unresolved). |
| `IMultiPlaneContextAccessor` (`AmbientMultiPlaneContextAccessor`) | **Singleton** *(or **Scoped** with fallback)* | Manages parent-linked lexical `BeginScope(IMultiPlaneContext)` frames. |
| `IMultiPlaneContext` | **Scoped** | Reads `IMultiPlaneContextAccessor.Current` for the active scope. |
| `ITenantScopeFactory` (`DefaultTenantScopeFactory`) | **Singleton** | Stateless factory creating isolated `IServiceScope` instances for background jobs. |
| `IMultiTenantJobExecutor` (`MultiTenantJobExecutor`) | **Singleton** | Iterates `(TenantId, CompanyId)` units in isolated async DI + multi-plane scopes. |
| `IDistributedCache` (`TenantDistributedCacheDecorator`) | **Scoped** | Wraps inner cache safely per scope using `ITenantContextAccessor` without captive singletons. |
| `InMemoryTenantStore<TTenant>` / `ConfigurationTenantStore<TTenant>` | **Singleton** | Thread-safe immutable/concurrent tenant catalogs. |
| `PostgreSqlTenantStore<TTenant>` / `HttpRemoteTenantStore<TTenant>` | **Scoped** | Per-request/job I/O store adapters, typically decorated by `CachedTenantStore<TTenant>`. |

---

## 7. Precedence & Conflict Detection (`ADR-003` & `ADR-008`)

To eliminate **tenant spoofing attacks**:

1. **Trust & Precedence Hierarchy:**
   - **Priority 1:** Authenticated Principal Claims (`ClaimTenantResolutionStrategy`: `tenant_id`, `tid`, `tenant`).
   - **Priority 2:** Verified Internal Gateway Header (`InternalGatewayHeaderTenantResolutionStrategy` with constant-time shared secret check).
   - **Priority 3:** Hostname / Subdomain (`HostNameTenantResolutionStrategy`).
   - **Priority 4:** Route Parameter (`RouteTenantResolutionStrategy`) or Base Path (`BasePathTenantResolutionStrategy`).
   - **Priority 5 (Opt-In Dev/Internal Only):** Raw HTTP Header (`HeaderTenantResolutionStrategy`).
2. **Non-Short-Circuiting Conflict Invariant:** Every registered strategy is evaluated on every request. If two strategies resolve distinct non-empty `TenantId` values, `TenantResolutionMiddleware` fails closed immediately by throwing `TenantResolutionConflictException` (or writing `HTTP 409 Conflict` Problem Details when `WriteProblemDetailsOnConflict = true`).

---

## 8. Connection Pool & Transaction Safety (`ADR-009`)

In pooled ADO.NET environments, session-level database state persists across recycled physical sockets unless bounded or deterministically scrubbed:

- **PostgreSQL (`Engine-Native Transaction Scope`):** Executes `SET LOCAL app.current_tenant_id = ...` (`set_config(..., true)`) inside an active transaction. PostgreSQL automatically clears `SET LOCAL` settings upon `COMMIT` or `ROLLBACK`.
- **SQL Server, Oracle, MySQL, MariaDB (`Wrapper-Reset Connection Scope`):** Returns a dedicated `DbTransaction` wrapper (`TenantSessionTransaction`, `OracleTenantSessionTransaction`, `MySqlTenantSessionTransaction`, `MariaDbTenantSessionTransaction`) that explicitly clears the session context on `Dispose`/`DisposeAsync` — and **immediately closes/severs the physical `DbConnection`** if the reset command fails, guaranteeing no tainted socket ever returns to the pool.
- **SQLite:** Isolates tenants into separate database files via `SqliteTenantConnectionFactory` (`{TenantId}` / `{Name}`) or resets `temp._current_tenant` on `SqliteTenantSessionTransaction` disposal.

---

## 9. Rejected Architecture Patterns

| Pattern | Status | Decision & Rationale |
| :--- | :---: | :--- |
| **Entity Framework Core Reflection Package** | **REJECTED** | [ADR-001](adr/adr-001-remove-entityframeworkcore-package.md): Blocks Native AOT, relies on reflection, and encourages application-only filters. |
| **Unscoped Mutable Static `AsyncLocal` Accessor** | **REJECTED** | [ADR-002](adr/adr-002-redesign-async-local-accessor.md) & [REJECT-007](adr/reject-007-tenant-id-implicit-threading-async-local-mutation.md): Unbounded static setters leak state; replaced by `ScopedTenantContextAccessor` and lexical `IDisposable` `ScopeNode` stacks. |
| **Header-First Override** | **REJECTED** | [ADR-003](adr/adr-003-reject-header-first-resolution.md): Vulnerable to spoofing; authenticated claims strictly take precedence. |
| **Null `TenantId` Platform Bypass** | **REJECTED** | [ADR-004](adr/adr-004-reject-null-tenantid-bypass.md): Empty/null IDs never bypass filters; cross-tenant operations require `ExecutionPlane.Control` / `IPlatformAdminContext` with audit reason. |
| **Automatic Global Query Filters** | **REJECTED** | [ADR-005](adr/adr-005-reject-automatic-global-tenant-filters.md): Leaves raw SQL, views, and database tier unprotected. |
| **Implicit SQL String Rewriting** | **REJECTED** | [ADR-007](adr/adr-007-reject-implicit-tenant-sql-rewriting.md) & [ADR-D01](adr/adr-d01-no-dynamic-sql-string-rewriting.md): Fragile AST/regex mutation in hot paths. |
| **Session-Level `SET` Without Reset** | **REJECTED** | [ADR-009](adr/adr-009-reject-set-session-rls.md): Leaks tenant state across pooled connections. |

---

## 10. Package Layering & Allowed Dependencies (All 16 Packages)

| Layer | Package(s) | Primary Responsibilities | Allowed Project & NuGet Dependencies | Forbidden Dependencies |
| :--- | :--- | :--- | :--- | :--- |
| **L0: Contracts** | `EricksonLopez.MultiTenancy.Abstractions` | `TenantId`, `ITenantInfo`, `ITenantContext`, `IMultiPlaneContext`, `ExecutionPlane`, `ICompanyContext`, `IBranchContext`, `IOrganizationContext`, `ITenantScope`, `ITenantStore`, `FeatureFlag`, `TenantErrors`, `MultiPlaneErrors` | .NET BCL, `EricksonLopez.Result` | Database drivers, ASP.NET Core, `Core` |
| **L1: Core Engine** | `EricksonLopez.MultiTenancy` | `ScopedTenantContextAccessor`, `DefaultTenantScopeFactory`, `MultiPlaneExecutionContext`, `AmbientMultiPlaneContextAccessor`, `MultiTenantJobExecutor`, `InMemoryTenantStore`, `CachedTenantStore`, `HttpRemoteTenantStore`, `MultiTenancyHealthCheck` | `Abstractions`, `Microsoft.Extensions.*` | Database drivers, ASP.NET Core |
| **L2: Analyzers** | `EricksonLopez.MultiTenancy.Analyzers` | Compile-time Roslyn analyzers & CodeFixes (`ELMT001`, `ELMT002`, `ELMT003`, `ELMT004`) | `Microsoft.CodeAnalysis.CSharp` (`netstandard2.0`, zero `ProjectReference`s) | All runtime packages |
| **L3: Web & Auth** | `EricksonLopez.MultiTenancy.AspNetCore`, `EricksonLopez.MultiTenancy.Authentication` | `TenantResolutionMiddleware`, `MultiPlaneContextMiddleware`, HTTP strategies, endpoint filters, `SignalRTenantIsolation`, `TenantOptionsCache`, per-tenant auth & cookie events | `AspNetCore` -> `Abstractions` + `Core` + `Microsoft.AspNetCore.App`; `Authentication` -> `AspNetCore` | Concrete database drivers |
| **L3: Caching & Config** | `EricksonLopez.MultiTenancy.Caching`, `EricksonLopez.MultiTenancy.Configuration` | `TenantDistributedCacheDecorator` (`IDistributedCache` key partitioning); `ConfigurationTenantStore` (`IConfiguration` catalog) | `Abstractions`, `Microsoft.Extensions.Caching.Abstractions` / `Microsoft.Extensions.Configuration` | `Core`, ASP.NET Core, DB drivers |
| **L4: Data Parameters** | `EricksonLopez.MultiTenancy.Dapper` | Explicit parameter builders (`WithTenant`, `CreateTenantParameters`, `WithOrganization`, `CreateMultiPlaneParameters`) | `Abstractions`, `Dapper` | Concrete database drivers |
| **L5: DB Dialects** | `PostgreSql`, `SqlServer`, `MySql`, `MariaDb`, `Oracle`, `Sqlite` | Engine-native `SET LOCAL` RLS, `SESSION_CONTEXT`, Oracle VPD, MySQL/MariaDB session variables, `SqliteTenantConnectionFactory`, `PostgreSqlTenantStore` | `Abstractions`, concrete ADO.NET driver (`Npgsql`, `SqlClient`, `MySqlConnector`, `Oracle`, `Sqlite`), `Dapper` (NuGet) | `EricksonLopez.MultiTenancy.Dapper`, `Core`, ASP.NET Core |
| **L6: Telemetry** | `EricksonLopez.MultiTenancy.OpenTelemetry` | `TenantActivitySource`, `TenantMetrics`, `ITenantTraceEnricher`, opt-in `SetTenantBaggage` | `Abstractions`, `OpenTelemetry.Api` | `Core`, database drivers, ASP.NET Core |
| **L7: Testing** | `EricksonLopez.MultiTenancy.Testing` | `FakeTenantStore`, `FakeTenantResolutionStrategy`, `TenantContextBuilder`, `MultiPlaneContextBuilder`, `TestTenantContext`, `TestMultiPlaneContext`, `FakeDbConnection` | `Abstractions`, .NET BCL | `Core`, ASP.NET Core, concrete DB drivers |

Architecture boundary enforcement is verified automatically by `EricksonLopez.MultiTenancy.ArchitectureTests` using ArchUnitNET and BCL `System.Reflection`.

---

## 11. Formal Tenant Isolation & RLS Invariant Contract

1. **(a) Preconditions:** Non-empty `TenantId`, active tenant (`IsActive == true`), least-privilege database application role (`ELMT004`), and an open database transaction for transaction-scoped RLS/session binding.
2. **(b) Consistency Boundary:** Single-assignment write-once `ScopedTenantContextAccessor` per DI scope; non-short-circuiting fail-closed conflict detection across resolution strategies (`ADR-008`); transaction-scoped `SET LOCAL` (PostgreSQL) or fail-closed wrapper reset with socket severance on failure (`SQL Server`, `Oracle`, `MySQL`, `MariaDB`); bounded eventual propagation across instances in `CachedTenantStore<TTenant>` (`ADR-D02`).
3. **(c) Failure Model:** `Result<ITenantInfo>` for `ITenantStore.GetTenantAsync` and `bool` for `TenantId.TryCreate`; fail-closed `HTTP 409`/`403`/`401`/`404` or `TenantResolutionConflictException` on boundary violations.
4. **(d) Temporal, TTL & Scope Lifetimes:** Bounded `AbsoluteExpirationRelativeToNow` / `SlidingExpiration` on `CachedTenantStore`; deterministic `ScopeNode` lexical stack restoration on `Dispose`/`DisposeAsync` (`ADR-002`).
5. **(e) Safety & Liveness Guarantees:** *Safety*: zero cross-tenant ADO.NET connection pool bleed and fail-closed `t:{tenantId:N}:{key}` distributed cache partitioning. *Liveness*: lock-free `Interlocked.CompareExchange` context slot and 64-stripe `SemaphoreSlim` stampede coalescing in `CachedTenantStore`.
