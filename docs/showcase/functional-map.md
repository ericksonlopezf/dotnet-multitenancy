# Functional Map & Formal Invariants — EricksonLopez.MultiTenancy

> **Version:** 3.0.0  
> **Architectural Archetype:** Archetype II — Mediation, Cross-Cutting State, Security, Resilience & Data  
> **Scope:** End-to-end execution lifecycle across all 16 `src/` packages (`Abstractions`, `Core`, `Analyzers`, `AspNetCore`, `Authentication`, `Caching`, `Configuration`, `Dapper`, `OpenTelemetry`, `PostgreSql`, `SqlServer`, `MySql`, `MariaDb`, `Oracle`, `Sqlite`, `Testing`)

---

## 1. End-to-End Archetype II Execution Pipeline

`EricksonLopez.MultiTenancy` implements a fail-closed, 6-stage isolation chain spanning HTTP/SignalR/background ingress, DI scope binding, cache and SQL parameterization, transaction-scoped database session context, observability, and deterministic resource release:

```mermaid
flowchart LR
    S1["1. Application Entry & Context/Tenant Resolution"] --> S2["2. Pipeline Interception & Multi-Plane/Claim Guard"]
    S2 --> S3["3. Resource Acquisition (Write-Once Scope / Cache Key / SQL Params)"]
    S3 --> S4["4. Core Execution & Storage (6 DB Dialects / 1:N Holding Jobs)"]
    S4 --> S5["5. Telemetry, Health & Result Wrapping"]
    S5 --> S6["6. Deterministic Release, Pool Reset & Scope Disposal"]
```

---

## 2. Per-Transition Contracts

| Stage | Input Type | Responsible Component(s) | Observable Mutation / Side Effect | Output Type |
|---|---|---|---|---|
| **1. Application Entry & Resolution** | `HttpContext`, `HubCallerContext`, `TenantId`, or `TenantCompanyScope` | `TenantResolutionMiddleware`, `MultiPlaneContextMiddleware`, `ITenantResolutionStrategy` (`Claim`, `InternalGatewayHeader`, `HostName`, `Route`, `BasePath`, `Header`, `Static`, `Delegate`), `DefaultTenantScopeFactory`, `MultiTenantJobExecutor` | Evaluates all registered strategies without short-circuiting; strips untrusted headers (`X-Tenant-ID`, `X-Company-ID`, `X-Plane`); queries `ITenantStore` / `ITenantLookupStore` | `Result<TenantId>`, `Result<ITenantInfo>`, `IMultiPlaneContext` |
| **2. Pipeline Interception & Guard** | `ITenantContext`, `IMultiPlaneContext`, `ClaimsPrincipal`, `FeatureFlag` | `TenantResolutionMiddleware` (ADR-008 conflict & claim checks), `RequireTenantFilter`, `RequireExecutionPlaneFilter`, `MultiPlaneContextValidator`, `TenantCookieAuthenticationEvents<TTenant>`, `SignalRTenantIsolation`, `MultiTenantSignalRHubFilter`, `IFeatureGate` | Rejects strategy conflicts (`409` / `TenantResolutionConflictException`), inactive tenants (`403` / `TenantInactiveException`), missing tenants (`401`/`404` / `TenantNotFoundException`), invalid planes (`MultiPlaneErrors`), or disabled features | Validated `ITenantContext` / `IMultiPlaneContext` or Fail-Closed `Result` / HTTP ProblemDetails |
| **3. Resource Acquisition** | `ITenantContext`, `IOrganizationContext`, `IMultiPlaneContext`, `ITenantInfo` | `ScopedTenantContextAccessor`, `AmbientTenantContextHolder`, `AmbientMultiPlaneContextAccessor`, `TenantDistributedCacheDecorator`, `TenantDapperExtensions`, `OrganizationDapperExtensions`, `MultiPlaneDapperExtensions`, `SqliteTenantConnectionFactory` | Write-once assignment to `ScopedTenantContextAccessor`; lexical `ScopeNode` push onto `AsyncLocal`; key prefixing `t:{tenantId:N}:{key}`; binds `@TenantId`, `@CompanyId`, `@BranchId` on `DynamicParameters`; validates SQLite `{Name}` path safety | Bound `IServiceScope`, prefixed cache key, `DynamicParameters`, or `DbConnection` |
| **4. Core Execution & Storage** | `DbConnection`, `NpgsqlConnection`, `ITenantContext`, `IOrganizationContext`, `IMultiPlaneContext` | `PostgreSqlRlsExtensions`, `PostgreSqlMultiPlaneRlsExtensions`, `UnifiedMultiPlaneRlsExtensions`, `PostgreSqlReadOnlyRlsBatchExtensions`, `PostgreSqlOrganizationRlsExtensions`, `SqlServerSessionContextExtensions`, `MySqlTenantExtensions`, `MariaDbTenantExtensions`, `OracleVpdExtensions`, `SqliteTenantExtensions`, `CachedTenantStore<TTenant>`, `PostgreSqlTenantStore<TTenant>` | Opens transaction and atomically applies `set_config(..., true)` / `sp_set_session_context` / `@app_tenant_id` / `DBMS_SESSION.SET_IDENTIFIER` / `temp._current_tenant`; executes queries under DB-tier RLS/VPD; caches catalog hits with 64-stripe `SemaphoreSlim` | `DbTransaction` / `NpgsqlTransaction`, materialized rows, `MultiPlaneReadOnlyPageResult<T>`, `IAsyncEnumerable<T>` |
| **5. Telemetry, Audit & Result Wrapping** | `ITenantContext`, `Activity`, `DbConnection` | `TenantActivitySource`, `TenantActivityExtensions`, `ITenantTraceEnricher`, `TenantMetrics`, `MultiTenancyHealthCheck`, `PostgreSqlRolePrivilegeVerifier`, `PostgreSqlRlsDiagnostics` | Attaches low-cardinality span tags (`tenant.id`, `tenant.name`, `tenant.source`, `tenant.is_active`), optional `SetTenantBaggage`, metrics counters/histograms; verifies `NOSUPERUSER NOBYPASSRLS` & `FORCE ROW LEVEL SECURITY` | `Activity`, `HealthCheckResult`, `Result<PostgreSqlRolePrivilegeReport>`, `Result` |
| **6. Deterministic Release & Disposal** | `DbTransaction`, `ITenantScope`, `IDisposable` (`ScopeNode`) | PostgreSQL `COMMIT`/`ROLLBACK`, `TenantSessionTransaction`, `OracleTenantSessionTransaction`, `MySqlTenantSessionTransaction`, `MariaDbTenantSessionTransaction`, `SqliteTenantSessionTransaction`, `MultiPlaneContextScope`, `DefaultTenantScope` | PostgreSQL purges `SET LOCAL` automatically; wrapper transactions execute session reset with `CancellationToken.None` (severing socket on failure); `ScopeNode` prunes disposed nodes out-of-order safely; DI scope disposes scoped services | Clean pooled `DbConnection` and restored ambient/DI scope |

---

## 3. The 5 Formal Invariant Axes

### Axis (a): Caller Preconditions
1. **Non-Empty Identity (`TenantId`):** `TenantId.Create(...)` and `MultiPlaneExecutionContext.ForTenant`/`ForHoldingCompany`/`ForM2M` reject `Guid.Empty` and malformed strings immediately. Untrusted boundary inputs must use `TenantId.From(...)` or `TenantId.TryCreate(...)`.
2. **Active Transaction Before RLS/Session Binding:** All `SetTenant*`, `ApplyMultiPlane*`, and `ApplyUnified*` helpers require an active non-null `DbTransaction` (and `ReadOnly` batch helpers reject pre-existing ambient transactions to avoid nested transaction corruption).
3. **Compile-Time Guardrails (`ELMT001`–`ELMT004`):** Consumers must never store tenant context types in static fields (`ELMT001`), inject scoped tenant contracts into singletons/workers (`ELMT002`), execute Dapper queries in tenant-aware types without `@TenantId` parameterization (`ELMT003`), or embed superuser database credentials (`postgres`, `sa`, `root`, `sys`, `system`) in connection strings (`ELMT004`).

### Axis (b): Atomicity & Consistency Boundary
1. **Write-Once Request Scope (`ScopedTenantContextAccessor`):** Once `TenantContext` is assigned inside a DI scope, any subsequent assignment throws `InvalidOperationException`, preventing mid-request tenant switching.
2. **Non-Short-Circuiting Resolution (`ADR-008`):** `TenantResolutionMiddleware` evaluates all registered `ITenantResolutionStrategy` implementations. Disagreement between any two non-empty strategies aborts atomically before invoking downstream endpoints or database stores.
3. **Single-Roundtrip Multi-Plane Database Initialization:** `PostgreSqlMultiPlaneRlsExtensions`, `UnifiedMultiPlaneRlsExtensions`, `SetOrganizationRlsContextBatchAsync`, and `PostgreSqlReadOnlyRlsBatchExtensions` apply all GUCs (`plane`, `tenant_id`, `company_id`, `branch_id`, `user_id`, `service_principal_id`, timeouts) and/or paged `COUNT` + `ITEMS` under a single `REPEATABLE READ READ ONLY` snapshot in one roundtrip.

### Axis (c): Failure Model (`Result`/`Error` vs Guard Exceptions)
1. **Expected Domain & Resolution Failures (`EricksonLopez.Result`):**
   - `TenantId.From(...)` returns `Result<TenantId>` with `TenantErrors.InvalidId`.
   - `ITenantStore.GetTenantAsync` / `ITenantLookupStore.GetTenantByIdentifierAsync` return `Result<TTenant>` with `TenantErrors.NotFound` or infrastructure failure errors.
   - `ITenantResolutionStrategy.ResolveTenantIdAsync` returns `ValueTask<Result<TenantId>>` with `TenantErrors.StrategyFailed`.
   - `MultiPlaneContextValidator.Validate` / `ValidateRequiredPlane`, `SignalRTenantIsolation.ValidateHubCallerScope*`, `IFeatureGate.EnsureEnabledAsync`, `PostgreSqlRolePrivilegeVerifier.VerifyConnectionString`/`VerifyRuntimeRoleAsync`, and `PostgreSqlRlsDiagnostics.VerifyStrictRlsCatalogAsync` return `Result` / `Result<T>` with `MultiPlaneErrors` or `Error.Forbidden` / `Error.Validation`.
2. **Invariant Violation & Security Guard Exceptions:**
   - `TenantNotFoundException`: Thrown by `ITenantContext.RequiredTenant` when unresolved, by `TenantOptionsCache` when `ThrowOnMissingTenant = true`, or by Dapper/dialect guards on missing tenant/company context.
   - `TenantInactiveException`: Thrown by `ITenantContext.RequiredTenant`, `DefaultTenantScopeFactory.CreateScope`, and `MultiTenantJobExecutor` when `!tenant.IsActive`.
   - `TenantResolutionConflictException`: Thrown by `TenantResolutionMiddleware` on ADR-008 conflict when `WriteProblemDetailsOnConflict = false`.
   - `ArgumentException` / `InvalidOperationException`: Thrown on invalid GUC identifiers, SQLite `{Name}` path traversal attempts, superuser runtime roles (`EnsureLeastPrivilegeRoleAsync`), or strict catalog violations (`EnsureStrictRlsCatalogAsync`).

### Axis (d): Temporal & Pool-Lifecycle Semantics
1. **Transaction-Local Database GUCs:** PostgreSQL `set_config(..., true)` and `SET LOCAL statement_timeout` / `lock_timeout` live strictly for the duration of the SQL transaction and are automatically purged on `COMMIT` or `ROLLBACK`.
2. **Fail-Closed Connection Pool Reset:** On SQL Server, Oracle, MySQL, MariaDB, and SQLite temp-table transactions, the `*TenantSessionTransaction` wrapper runs reset SQL with `CancellationToken.None` on `Commit`, `Rollback`, or `Dispose`/`DisposeAsync` — and closes/severs the underlying `DbConnection` if reset fails so tainted sockets never re-enter the pool.
3. **Bounded Cache Retention (`ADR-D02`):** `CachedTenantStore<TTenant>` enforces bounded `AbsoluteExpirationRelativeToNow`, `SlidingExpiration`, and `NegativeCacheExpirationRelativeToNow` TTLs; `TenantOptionsCache<TOptions, TTenant>` bounds entries with LRU eviction (`MaxCapacity`); `InMemoryTenantStore<TTenant>` supports optional `maxCapacity` bounds.

### Axis (e): Safety & Liveness Guarantees Under Concurrency
1. **Concurrency Safety:** `InMemoryTenantStore<TTenant>` uses `ConcurrentDictionary` with atomic `ReadOnlySpan<char>` alternate lookups (`net10.0`). `CachedTenantStore<TTenant>` uses 64-stripe `SemaphoreSlim` locking to coalesce cache stampedes without global serialization.
2. **Async-Flow Lexical Isolation (`ADR-002`, `REJECT-007`):** `AmbientTenantContextHolder` and `AmbientMultiPlaneContextAccessor` use immutable parent-linked `ScopeNode` frames inside `AsyncLocal`, deterministically pruning disposed frames even under out-of-order disposal or forked tasks.
3. **Fault-Isolated 1:N Holding Jobs:** `MultiTenantJobExecutor.ForEachActiveCompanyAsync` isolates each `(TenantId, CompanyId)` iteration in its own `AsyncServiceScope`, `ITenantContextAccessor`, `AmbientTenantContextHolder`, and `IMultiPlaneContextAccessor` frame, catching non-cancellation faults per company via `onCompanyFailure` without halting healthy sibling companies.

---

## 4. Runtime Sequence & State Diagrams (Mermaid 12)

### Multi-Plane HTTP Request & Storage Sequence

```mermaid
sequenceDiagram
    autonumber
    actor Client as "HTTP Client"
    participant MW1 as "TenantResolutionMiddleware"
    participant MW2 as "MultiPlaneContextMiddleware"
    participant Val as "MultiPlaneContextValidator"
    participant Cache as "TenantDistributedCacheDecorator"
    participant PG as "PostgreSqlMultiPlaneRlsExtensions"

    Client->>MW1: "HTTP Request (Claims + Headers)"
    MW1->>MW1: "Evaluate all ITenantResolutionStrategy"
    alt "Strategy Conflict"
        MW1-->>Client: "HTTP 409 Conflict (ADR-008)"
    else "Resolved Active Tenant"
        MW1->>MW2: "Next(HttpContext)"
        MW2->>MW2: "Scrub untrusted headers and bind verified claims"
        MW2->>Val: "Validate(IMultiPlaneContext)"
        alt "Plane Invariant Violated"
            Val-->>MW2: "Result.Failure(MultiPlaneErrors)"
            MW2-->>Client: "HTTP 403 Forbidden"
        else "Valid Plane Context"
            MW2->>Cache: "GetAsync(key) -> t:{tenantId:N}:{key}"
            MW2->>PG: "BeginMultiPlaneWriteTransactionAsync(context)"
            PG-->>MW2: "DbTransaction with set_config(..., true)"
            MW2-->>Client: "HTTP 200 OK (Scope & Tx Disposed)"
        end
    end
```

### Multi-Plane Execution & Transaction State Machine

```mermaid
stateDiagram-v2
    [*] --> "Unspecified" : "Default / Pre-Authentication"
    "Unspecified" --> "Control" : "ForControlPlane (No TenantId or CompanyId)"
    "Unspecified" --> "Tenant" : "ForTenant / ForHoldingCompany"
    "Unspecified" --> "M2M" : "ForM2M (ServicePrincipalId, No UserId)"
    "Unspecified" --> "Bootstrap" : "ForBootstrap (Background Only)"
    "Tenant" --> "TransactionBound" : "BeginMultiPlaneWriteTransactionAsync"
    "M2M" --> "TransactionBound" : "BeginMultiPlaneReadOnlyTransactionAsync"
    "Control" --> "TransactionBound" : "ApplyMultiPlaneReadOnlyRlsAsync"
    "TransactionBound" --> "Committed" : "CommitAsync (GUCs Purged)"
    "TransactionBound" --> "RolledBack" : "RollbackAsync / DisposeAsync"
    "Committed" --> [*] : "Clean Connection Returned to Pool"
    "RolledBack" --> [*] : "Clean Connection or Severed Socket"
```
