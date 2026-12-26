# Feature Status Matrix — EricksonLopez.MultiTenancy

> **Version:** `3.0.0`  
> **Status:** Active (`16` Production Packages | `net10.0` + `netstandard2.0`)

---

## 1. Core Identity, 1:N Holding & 5-Plane Model (`EricksonLopez.MultiTenancy.Abstractions`)

| Feature ID | Feature Description | Status | Security Value | Architectural Value | Native AOT | Decision |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: |
| **C-01** | `TenantId` non-empty `readonly record struct` (`Guid`, UUIDv7 `TenantId.NewId()`) | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |
| **C-02** | `TenantId.TryCreate` / `ISpanParsable<TenantId>` zero-alloc span parsing | Implemented | 🟠 High | High | ✅ Safe | **KEEP** |
| **C-03** | `ITenantInfo` & `TenantInfo` immutable metadata contract | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |
| **C-04** | `ExecutionPlane` (`Unspecified`, `Control`, `Tenant`, `M2M`, `Bootstrap`) | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP (v3.1)** |
| **C-05** | `IMultiPlaneContext` & `MultiPlaneContextValidator` fail-closed matrix | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP (v3.1)** |
| **C-06** | `ICompanyContext`, `IBranchContext`, `IOrganizationContext` (1:N Holding) | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP (v3.1)** |
| **C-07** | `FeatureFlag` & `IFeatureGate` fail-closed feature gating contracts | Implemented | 🟠 High | Medium | ✅ Safe | **KEEP (v3.1)** |
| **C-08** | `IPlatformAdminContext` audited cross-tenant administration (`ADR-004`) | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |

---

## 2. Tenant Context, Lifecycles & Background Jobs (`EricksonLopez.MultiTenancy`)

| Feature ID | Feature Description | Status | Security Value | Architectural Value | Native AOT | Decision |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: |
| **T-01** | `ITenantContext` / `TenantContext<TTenant>` (`RequiredTenant` active check) | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |
| **T-02** | `ScopedTenantContextAccessor` atomic write-once DI-scoped accessor | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP (ADR-002)** |
| **T-03** | Unscoped mutable static `AsyncLocal` accessor | Rejected | 🔴 Critical | None | ❌ Risk | **REJECT (ADR-002 / REJECT-007)** |
| **T-04** | `AmbientTenantContextHolder` & `AmbientMultiPlaneContextAccessor` lexical `IDisposable` scopes | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |
| **B-01** | `ITenantScopeFactory` / `DefaultTenantScopeFactory` (`ITenantScope`) | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |
| **B-02** | `IMultiTenantJobExecutor` / `MultiTenantJobExecutor` (`TenantCompanyScope` fault-isolated loops) | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP (v3.1)** |

---

## 3. HTTP Ingress, SignalR & Per-Tenant Auth (`AspNetCore`, `Authentication`)

| Feature ID | Feature Description | Status | Security Value | Architectural Value | Native AOT | Decision |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: |
| **R-01** | `TenantResolutionMiddleware` with ADR-008 conflict detection (`409` / Exception) | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP (ADR-008)** |
| **R-02** | `ClaimTenantResolutionStrategy` (default claims-first precedence) | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP (ADR-003)** |
| **R-03** | `InternalGatewayHeaderTenantResolutionStrategy` (shared-secret gateway header) | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |
| **R-04** | `HostName`, `Route`, `BasePath`, `Delegate`, `Static`, and opt-in `Header` strategies | Implemented | 🟠 High | High | ✅ Safe | **KEEP** |
| **R-05** | `MultiPlaneContextMiddleware` & `[RequireExecutionPlane]` endpoint filter | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP (v3.1)** |
| **R-06** | `RequireTenantFilter` (`.RequireTenant()`) & `.AllowAnonymousTenant()` | Implemented | 🟠 High | Medium | ✅ Safe | **KEEP** |
| **R-07** | `SignalRTenantIsolation` group partitioning & caller scope validation | Implemented | 🟠 High | Medium | ✅ Safe | **KEEP (v3.1)** |
| **R-08** | `TenantOptionsCache` (`AddPerTenantOptions`) & `AddPerTenantAuthentication` / `TenantCookieAuthenticationEvents` | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |

---

## 4. Distributed Caching & Tenant Stores (`Caching`, `Core`, `Configuration`, `PostgreSql`)

| Feature ID | Feature Description | Status | Security Value | Architectural Value | Native AOT | Decision |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: |
| **S-01** | `TenantDistributedCacheDecorator` (`AddTenantDistributedCache()`) `IDistributedCache` prefixing | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP (v3.1)** |
| **S-02** | `InMemoryTenantStore<TTenant>` (optional `maxCapacity` bound) | Implemented | 🟡 Medium | High | ✅ Safe | **KEEP** |
| **S-03** | `CachedTenantStore<TTenant>` (`IMemoryCache` with 64-stripe stampede locks) | Implemented | 🟡 Medium | High | ✅ Safe | **KEEP** |
| **S-04** | `HttpRemoteTenantStore<TTenant>` | Implemented | 🟠 High | High | ✅ Safe | **KEEP** |
| **S-05** | `ConfigurationTenantStore<TTenant>` | Implemented | 🟠 High | High | ✅ Safe | **KEEP** |
| **S-06** | `PostgreSqlTenantStore<TTenant>` | Implemented | 🟠 High | High | ✅ Safe | **KEEP** |
| **S-07** | `MultiTenancyHealthCheck` | Implemented | 🟢 Low | Medium | ✅ Safe | **KEEP** |

---

## 5. Database Dialects & Dapper (`Dapper`, `PostgreSql`, `SqlServer`, `MySql`, `MariaDb`, `Oracle`, `Sqlite`)

| Feature ID | Feature Description | Status | Security Value | Architectural Value | Native AOT | Decision |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: |
| **D-00** | `TenantDapperExtensions`, `OrganizationDapperExtensions`, `MultiPlaneDapperExtensions` | Implemented | 🔴 Critical | High | ✅ Safe¹ | **KEEP** |
| **D-01** | PostgreSQL `SET LOCAL` RLS, 1:N Org RLS, 5-Plane RLS, Read-Only Batches & Role Verifier | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP (ADR-009)** |
| **D-02** | SQL Server `SESSION_CONTEXT` + `TenantSessionTransaction` | Implemented | 🔴 Critical | High | ❌ (`SqlClient`) | **KEEP** |
| **D-03** | MySQL `@app_tenant_id` + `MySqlTenantSessionTransaction` | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |
| **D-04** | MariaDB `@app_tenant_id` + `MariaDbTenantSessionTransaction` | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |
| **D-05** | Oracle VPD (`DBMS_SESSION.SET_IDENTIFIER`) + `OracleTenantSessionTransaction` | Implemented | 🔴 Critical | High | ❌ (`ODP.NET`) | **KEEP** |
| **D-06** | SQLite `SqliteTenantConnectionFactory` (`{TenantId}`, `{Name}`) & `temp._current_tenant` | Implemented | 🔴 Critical | High | ✅ Safe | **KEEP** |

---

## 6. Observability, Roslyn Analyzers & Testing (`OpenTelemetry`, `Analyzers`, `Testing`)

| Feature ID | Feature Description | Status | Security Value | Architectural Value | Native AOT | Decision |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: |
| **O-01** | `TenantActivitySource`, `ITenantTraceEnricher`, and opt-in `SetTenantBaggage` | Implemented | 🟡 Medium | High | ✅ Safe | **KEEP (ADR-012)** |
| **O-02** | `TenantMetrics` low-cardinality OpenTelemetry counters & histogram | Implemented | 🟢 Low | Medium | ✅ Safe | **KEEP (ADR-012)** |
| **A-01** | Roslyn Analyzer `ELMT001` (Static Tenant Context Field / Property + CodeFix) | Implemented | 🔴 Critical | High | N/A | **KEEP** |
| **A-02** | Roslyn Analyzer `ELMT002` (Captive Tenant Context in Singleton / Hosted Worker) | Implemented | 🔴 Critical | High | N/A | **KEEP** |
| **A-03** | Roslyn Analyzer `ELMT003` (Dapper Query Without Tenant Parameter + CodeFix) | Implemented | 🟠 High | High | N/A | **KEEP** |
| **A-04** | Roslyn Analyzer `ELMT004` (Database Superuser Connection String Detection) | Implemented | 🔴 Critical | High | N/A | **KEEP** |
| **K-01** | `FakeTenantStore`, `FakeTenantResolutionStrategy`, `TenantContextBuilder`, `MultiPlaneContextBuilder` | Implemented | 🟢 Low | High | ✅ Safe | **KEEP** |
| **K-02** | `TestTenantContext`, `TestMultiPlaneContext`, `FakeDbConnection` ADO.NET test doubles | Implemented | 🟢 Low | High | ✅ Safe | **KEEP** |

---

## 7. Package Compatibility Matrix (All 16 Packages)

Target framework and Native AOT attributes derived directly from `src/*/*.csproj`:

| Package | `net10.0` | `netstandard2.0` | NativeAOT | Trimming |
| :--- | :---: | :---: | :---: | :---: |
| `EricksonLopez.MultiTenancy.Abstractions` | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy` (Core) | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Analyzers` | — | ✅ | N/A | N/A |
| `EricksonLopez.MultiTenancy.AspNetCore` | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Authentication` | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Caching` | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Configuration` | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Dapper` | ✅ | — | ✅¹ | ✅¹ |
| `EricksonLopez.MultiTenancy.PostgreSql` | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.SqlServer` | ✅ | — | ❌² | ❌² |
| `EricksonLopez.MultiTenancy.MySql` | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.MariaDb` | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Oracle` | ✅ | — | ❌² | ❌² |
| `EricksonLopez.MultiTenancy.Sqlite` | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.OpenTelemetry` | ✅ | — | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Testing` | ✅ | — | ✅ | ✅ |

> - ¹ Pair consumer Dapper `QueryAsync<T>` calls with `Dapper.AOT` under `PublishAot=true`.
> - ² `SqlServer` (`Microsoft.Data.SqlClient`) and `Oracle` (`Oracle.ManagedDataAccess.Core`) set `<IsAotCompatible>false</IsAotCompatible>` due to upstream driver reflection limitations.

---

## 8. Central Package Management — Pinned Dependency Versions (`v3.0.0`)

All NuGet dependency versions are centrally pinned in [`Directory.Packages.props`](../Directory.Packages.props):

### Production Dependencies

| Package | Version | Consumer Layer |
| :--- | :--- | :--- |
| `EricksonLopez.Result` | `4.0.0` | `Abstractions` (L0) |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | `10.0.12` | `Core` (L1), `Caching` (L3) |
| `Microsoft.Extensions.DependencyInjection` | `10.0.12` | `Core` (L1) |
| `Microsoft.Extensions.Options` | `10.0.12` | `Core` (L1), `Configuration` (L3) |
| `Microsoft.Extensions.Configuration.Abstractions` | `10.0.12` | `Configuration` (L3) |
| `Microsoft.Extensions.Caching.Abstractions` | `10.0.12` | `Core` (L1), `Caching` (L3) |
| `Microsoft.Extensions.Caching.Memory` | `10.0.12` | `Core` (L1) |
| `Microsoft.Extensions.Diagnostics.HealthChecks.Abstractions` | `10.0.12` | `Core` (L1) |
| `OpenTelemetry.Api` | `1.19.1` | `OpenTelemetry` (L6) |
| `Dapper` | `2.1.89` | `Dapper` (L4), `PostgreSql` (L5, Dapper batch extensions) |
| `Npgsql` | `10.0.3` | `PostgreSql` (L5) |
| `Microsoft.Data.SqlClient` | `7.1.2` | `SqlServer` (L5) |
| `MySqlConnector` | `2.6.2` | `MySql` (L5), `MariaDb` (L5) |
| `Oracle.ManagedDataAccess.Core` | `23.26.401` | `Oracle` (L5) |
| `Microsoft.Data.Sqlite` | `10.0.12` | `Sqlite` (L5) |
| `SQLitePCLRaw.bundle_e_sqlite3` | `3.0.5` | `Sqlite` (L5) |
| `Microsoft.CodeAnalysis.CSharp` / `Workspaces` | `5.9.0` | `Analyzers` (L2) |

### Test, Benchmark & Governance Dependencies

| Package | Version | Usage |
| :--- | :--- | :--- |
| `Microsoft.NET.Test.Sdk` | `18.10.1` | MSBuild test adapter |
| `xunit` / `xunit.runner.visualstudio` | `2.9.3` / `4.0.0` | xUnit test execution |
| `AwesomeAssertions` | `9.6.0` | Fluent assertion library |
| `NSubstitute` | `6.2.0` | Mocking framework |
| `coverlet.msbuild` / `coverlet.collector` | `10.0.1` | Code coverage collection |
| `TngTech.ArchUnitNET.xUnit` | `0.13.4` | Architecture boundary tests (+ BCL `System.Reflection`) |
| `BenchmarkDotNet` | `0.15.8` | Performance & allocation benchmarks |
| `Microsoft.CodeAnalysis.PublicApiAnalyzers` | `5.6.0` | Public API surface tracking |
| `Microsoft.SourceLink.GitHub` | `10.0.401` | Deterministic SourceLink metadata |
