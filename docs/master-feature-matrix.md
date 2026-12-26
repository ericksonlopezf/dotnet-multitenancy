# Master Feature Matrix & Capability Inventory — EricksonLopez.MultiTenancy

> **Version**: `3.0.0`  
> **Status**: Production Ready  
> **Architecture**: Clean Architecture / DDD / 5-Plane & 1:N Holding / 4-Layer Defense-in-Depth  
> **Supported Runtimes**: `.NET 10.0 LTS` (`netstandard2.0` for Roslyn Analyzers)  

---

## 1. Package Inventory & Architectural Boundaries (All 16 Packages)

| Package Name | Layer / Scope | Primary Responsibilities | Target Frameworks | Native AOT |
|---|---|---|---|:---:|
| `EricksonLopez.MultiTenancy.Abstractions` | **L0: Core Contracts** | `TenantId`, `ITenantInfo`, `ITenantContext`, `IMultiPlaneContext`, `ExecutionPlane`, `ICompanyContext`, `IBranchContext`, `IOrganizationContext`, `ITenantStore`, `ITenantScope`, `FeatureFlag`, `TenantErrors`, `MultiPlaneErrors`. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy` | **L1: Core Engine** | `ScopedTenantContextAccessor`, `DefaultTenantScopeFactory`, `MultiPlaneExecutionContext`, `AmbientMultiPlaneContextAccessor`, `MultiTenantJobExecutor`, `InMemoryTenantStore`, `CachedTenantStore`, `HttpRemoteTenantStore`, `MultiTenancyHealthCheck`. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy.Analyzers` | **L2: Static Analysis** | Standalone Roslyn Analyzers & CodeFixes `ELMT001`, `ELMT002`, `ELMT003`, `ELMT004` (`DevelopmentDependency`). | `netstandard2.0` | N/A (Compile-Time) |
| `EricksonLopez.MultiTenancy.AspNetCore` | **L3: Web & SignalR** | `TenantResolutionMiddleware`, `MultiPlaneContextMiddleware`, Claim/Host/Route/BasePath/GatewayHeader strategies, `.RequireTenant()`, `[RequireExecutionPlane]`, `SignalRTenantIsolation`, `TenantOptionsCache`. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy.Authentication` | **L3: Security / Auth** | `AddPerTenantAuthentication`, per-tenant scheme & cookie options isolation, `TenantCookieAuthenticationEvents`. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy.Caching` | **L3: Distributed Cache** | Fail-closed `TenantDistributedCacheDecorator` (`AddTenantDistributedCache()`) partitioning `IDistributedCache` keys as `t:{tenantId:N}:{key}`. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy.Configuration` | **L3: Configuration** | `ConfigurationTenantStore<TTenant>` & `AddConfigurationTenantStore<TTenant>()` backed by `IConfiguration`. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy.Dapper` | **L4: Data Parameters** | Explicit parameter builders (`CreateTenantParameters`, `WithTenant`, `WithOrganization`, `CreateMultiPlaneParameters`). | `net10.0` | ✅¹ |
| `EricksonLopez.MultiTenancy.PostgreSql` | **L5: Database Dialect** | PostgreSQL `SET LOCAL` RLS, 1:N Organization & 5-Plane RLS, read-only pipelined batches, role privilege verifier, `PostgreSqlTenantStore`. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy.SqlServer` | **L5: Database Dialect** | SQL Server `sp_set_session_context` + `TenantSessionTransaction` deterministic reset wrapper. | `net10.0` | ❌² |
| `EricksonLopez.MultiTenancy.MySql` | **L5: Database Dialect** | MySQL `@app_tenant_id` session variable + `MySqlTenantSessionTransaction` deterministic reset wrapper. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy.MariaDb` | **L5: Database Dialect** | MariaDB `@app_tenant_id` session variable + `MariaDbTenantSessionTransaction` deterministic reset wrapper. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy.Oracle` | **L5: Database Dialect** | Oracle VPD `DBMS_SESSION.SET_IDENTIFIER` + `OracleTenantSessionTransaction` deterministic reset wrapper. | `net10.0` | ❌² |
| `EricksonLopez.MultiTenancy.Sqlite` | **L5: Database Dialect** | `SqliteTenantConnectionFactory` (`{TenantId}`, `{Name}`) DB-per-tenant routing & `temp._current_tenant` session isolation. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy.OpenTelemetry` | **L6: Observability** | `TenantActivitySource`, `ITenantTraceEnricher`, low-cardinality `TenantMetrics`, opt-in `SetTenantBaggage`. | `net10.0` | ✅ |
| `EricksonLopez.MultiTenancy.Testing` | **L7: Test Harness** | `TenantContextBuilder`, `MultiPlaneContextBuilder`, `TestTenantContext`, `TestMultiPlaneContext`, `FakeTenantStore`, `FakeTenantResolutionStrategy`, `FakeDbConnection`. | `net10.0` | ✅ |

> - ¹ **`EricksonLopez.MultiTenancy.Dapper`:** Parameter builders are reflection-free; pair consumer `QueryAsync<T>` calls with `Dapper.AOT` when publishing with `PublishAot=true`.
> - ² **`SqlServer` & `Oracle`:** Set `<IsAotCompatible>false</IsAotCompatible>` due to upstream `Microsoft.Data.SqlClient` and `Oracle.ManagedDataAccess.Core` reflection/trimming limitations.

---

## 2. 4-Layer Defense-in-Depth Security Matrix

| Layer | Enforcement Mechanism | Failure Mode If Broken | Protection Provided By |
|---|---|---|---|
| **Layer 1: Explicit Parameterization** | `CreateTenantParameters()` / `WithTenant()` / `WithOrganization()` / `CreateMultiPlaneParameters()` | Missing filter caught at compile time by Roslyn Analyzer `ELMT003`. | Application Code + Roslyn `ELMT003` |
| **Layer 2: Scoped Context & Cache Isolation** | `ScopedTenantContextAccessor`, `MultiPlaneContextValidator`, `TenantDistributedCacheDecorator` | Prevents concurrent cross-talk & cache poisoning; guarded at compile time by `ELMT001` & `ELMT002`. | DI Container + Roslyn `ELMT001`/`ELMT002` |
| **Layer 3: Transaction-Scoped Session Context** | `SET LOCAL` (PostgreSQL) or fail-closed `DbTransaction` wrappers (`SqlServer`, `Oracle`, `MySql`, `MariaDb`, `Sqlite`) | Clears session variable on commit/dispose or severs physical socket on reset failure. | Dialect Transaction Wrappers (`ADR-009`) |
| **Layer 4: Database Kernel / Privilege Enforcement** | `FORCE ROW LEVEL SECURITY`, `SECURITY POLICY`, `DBMS_RLS` VPD, Invoker-Function Views + Triggers, or DB-per-Tenant files | Rejects cross-tenant reads/writes at the storage tier; superuser bypass prevented by `ELMT004`. | Database Engine + Roslyn `ELMT004` |

---

## 3. Database Dialect Feature Matrix

| Dialect | Package | Database-Tier Enforcement | Session Context Mechanism | Native AOT | Connection Pooling Guarantee |
|---|---|---|---|:-:|---|
| **PostgreSQL** | `EricksonLopez.MultiTenancy.PostgreSql` | Engine-native `FORCE ROW LEVEL SECURITY` | `SET LOCAL app.current_tenant_id` | ✅ | ✅ Engine-native transaction scope (auto-cleared) |
| **SQL Server** | `EricksonLopez.MultiTenancy.SqlServer` | Engine-native `CREATE SECURITY POLICY` | `EXEC sp_set_session_context` | ❌ (`SqlClient`) | 🛡️ Wrapper-reset (`TenantSessionTransaction` + socket sever fallback) |
| **MySQL** | `EricksonLopez.MultiTenancy.MySql` | Invoker Function + `VIEW WITH CASCADED CHECK OPTION` + Triggers | `SET @app_tenant_id = @Value` | ✅ | 🛡️ Wrapper-reset (`MySqlTenantSessionTransaction` + socket sever fallback) |
| **MariaDB** | `EricksonLopez.MultiTenancy.MariaDb` | Invoker Function + `VIEW WITH CASCADED CHECK OPTION` + Triggers | `SET @app_tenant_id = @Value` | ✅ | 🛡️ Wrapper-reset (`MariaDbTenantSessionTransaction` + socket sever fallback) |
| **Oracle** | `EricksonLopez.MultiTenancy.Oracle` | Engine-native `DBMS_RLS` VPD | `DBMS_SESSION.SET_IDENTIFIER` | ❌ (`ODP.NET`) | 🛡️ Wrapper-reset (`OracleTenantSessionTransaction` + socket sever fallback) |
| **SQLite** | `EricksonLopez.MultiTenancy.Sqlite` | Database-per-Tenant File / `temp._current_tenant` | `SqliteTenantConnectionFactory` / Temp Table | ✅ | ✅ Isolated file or wrapper-reset temp table |

---

## 4. Tenant Resolution Strategies

| Strategy Name | Source Mechanism | Trust Precedence | Conflict Detection (`ADR-008`) | Customization |
|---|---|:---:|:---:|---|
| **Claim** | Authenticated `tenant_id`, `tid`, `tenant` claims | 1 (Highest — Default) | ✅ Fail-Closed (`409` / Exception) | Custom claim type (`TenantClaimType`) |
| **InternalGatewayHeader** | `X-Tenant-ID` + constant-time `X-Gateway-Secret` | 2 (Verified Edge Proxy) | ✅ Fail-Closed (`409` / Exception) | Custom tenant & secret header names |
| **HostName** | Subdomain / FQDN (`acme.domain.com`) | 3 | ✅ Fail-Closed (`409` / Exception) | `HostNameTenantResolutionStrategyOptions` |
| **Route** | Route value (`/api/{tenantId}/...`) | 4 | ✅ Fail-Closed (`409` / Exception) | Custom route parameter + `TenantRouteConstraint` |
| **BasePath** | URL path segment (`/{tenant}/api/...`) | 5 | ✅ Fail-Closed (`409` / Exception) | Segment index |
| **Header** | Raw HTTP header (`X-Tenant-ID`, dev/internal opt-in) | 6 (Lowest — Opt-In) | ✅ Fail-Closed (`409` / Exception) | Custom header name |
| **Delegate** | Custom async lambda | Custom | ✅ Fail-Closed (`409` / Exception) | Full programmatic control |
| **Static** | Fixed `TenantId` for single-tenant / test hosts | Standalone | ✅ Fail-Closed (`409` / Exception) | Deterministic binding |
