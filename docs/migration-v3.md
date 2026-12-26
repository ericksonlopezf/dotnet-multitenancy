# Migration Guide: v2.0.0 to v3.0.0

> **Target Version:** `3.0.0` | **Baseline:** `2.0.0` (NuGet.org)  
> **Supported Target Frameworks:** `net10.0` (`netstandard2.0` for `EricksonLopez.MultiTenancy.Analyzers`)

This guide consolidates all breaking changes (`BC-018` through `BC-027`), package layout adjustments, dependency upgrades, and new capabilities introduced between **`v2.0.0`** and **`v3.0.0`**.

---

## 1. Breaking Changes Summary

| ID | Package / Symbol | Nature | Required Consumer Action |
|:---|:---|:---|:---|
| **BC-018** | `EricksonLopez.MultiTenancy.Sqlite` (`SqliteTenantConnectionFactory`) | Binary (`CP0002`) & reflection removal | Recompile against `v3.0.0`; optionally pass `cs => new SqliteConnection(cs)` instead of relying on `Assembly.Load`. |
| **BC-019** | `EricksonLopez.MultiTenancy.Testing` (`TestTenantContext.RequiredTenant`) | Behavioral parity | Set `isActive: true` on active test fixtures or assert `TenantInactiveException` for inactive tenants. |
| **BC-020** | `EricksonLopez.MultiTenancy.Sqlite` (`SqliteTenantExtensions.SetTenantContextAsync`) | Behavioral fail-closed | Ensure `tenant.Id` is a non-empty `TenantId`; `Guid.Empty` now throws `TenantNotFoundException`. |
| **BC-021** | `EricksonLopez.MultiTenancy.Analyzers` | Package layout (`PKV006`) | Reference as an analyzer-only package (`analyzers/dotnet/cs/`); `lib/netstandard2.0/` was removed. |
| **BC-022** | `EricksonLopez.MultiTenancy.Abstractions` | Dependency major bump | Align transitive `EricksonLopez.Result` references to `4.0.0` (`RESULT001` reference-type `Result<T>` rules). |
| **BC-023** | All 15 runtime packages | Packaging / TFM floor | Upgrade consuming applications to `net10.0` (`.NET 10 LTS`); `net8.0` and `net9.0` were dropped. |
| **BC-024** | `EricksonLopez.MultiTenancy.AspNetCore` | Behavioral fail-closed | Expect HTTP `403` for inactive tenants (`RejectInactiveTenants = true`) and HTTP `503` on store faults. |
| **BC-025** | `EricksonLopez.MultiTenancy.Abstractions` (`TenantInfo`) | Immutability / redaction | `TenantInfo.Properties` is copied to `ReadOnlyDictionary`; `ToString()` emits `[REDACTED]` for `ConnectionString`. |
| **BC-026** | `EricksonLopez.MultiTenancy.Abstractions` (`TenantId`) | UUIDv7 & NRT | `TenantId.NewId()` emits RFC 9562 UUIDv7; recompile against updated `TenantId.Equals(object)` NRT contract. |
| **BC-027** | `EricksonLopez.MultiTenancy` (`HttpRemoteTenantStore`) | Security fail-closed | Non-loopback remote endpoints require `https://` (`RequireHttps = true`); path-traversal characters are rejected. |

---

## 2. Step-by-Step Code Migration

### A. `SqliteTenantConnectionFactory` (`BC-018`)

`SqliteTenantConnectionFactory(string)` was replaced with `SqliteTenantConnectionFactory(string connectionStringTemplate, Func<string, DbConnection>? connectionFactory = null)` to eliminate `Assembly.Load` reflection and guarantee Native AOT compatibility:

```csharp
using Microsoft.Data.Sqlite;
using EricksonLopez.MultiTenancy.Sqlite;

// Option 1: Direct AOT-safe default (recompilation required from v2.0.0 binary)
var factory = new SqliteTenantConnectionFactory("Data Source=data/{TenantId}.db;");

// Option 2: Explicit connection factory delegate
var customFactory = new SqliteTenantConnectionFactory(
    "Data Source=data/{TenantId}.db;",
    connectionString => new SqliteConnection(connectionString));

using var connection = factory.CreateConnection(tenant);
await connection.OpenAsync(cancellationToken);
```

### B. `TestTenantContext.RequiredTenant` (`BC-019`)

```csharp
// Active tenant fixtures must explicitly specify isActive: true
var activeTenant = new TenantInfo(TenantId.NewId(), "Acme Corp", isActive: true);
var context = new TestTenantContext(activeTenant);
ITenantInfo resolved = context.RequiredTenant;

// Inactive tenants now throw TenantInactiveException (matching TenantContext)
var suspended = new TenantInfo(TenantId.NewId(), "Suspended Corp", isActive: false);
var suspendedContext = new TestTenantContext(suspended);
Assert.Throws<TenantInactiveException>(() => _ = suspendedContext.RequiredTenant);
```

### C. `EricksonLopez.Result 4.0.0` Alignment (`BC-022`)

Ensure your solution resolves `EricksonLopez.Result` `4.0.0`. Types wrapped in `Result<T>` must satisfy `RESULT001` (reference types or `Error` wrappers rather than value-type structs).

---

## 3. New Capabilities in `v3.0.0`

- **Distributed Cache Partitioning (`EricksonLopez.MultiTenancy.Caching`)**: New 16th package decorating `IDistributedCache` via `services.AddTenantDistributedCache()` (`t:{tenantId:N}:{key}`).
- **5-Plane Execution Topology (`ExecutionPlane`, `IMultiPlaneContext`, `MultiPlaneContextMiddleware`)**: Zero-trust ASP.NET Core transport scrubbing, `AsyncLocal` scope stack (`AmbientMultiPlaneContextAccessor`), and PostgreSQL 16+ transaction-scoped `set_config(..., true)` RLS (`PostgreSqlMultiPlaneRlsExtensions`, `PostgreSqlRolePrivilegeVerifier`).
- **1:N Enterprise Holding Background Orchestration**: `IMultiTenantJobExecutor`, `MultiTenantJobExecutor`, `ITenantCompanyDiscoveryService`, and `FeatureFlag` / `IFeatureGate`.
- **Pure `.NET 10.0 LTS` Baseline**: All 15 runtime packages target pure `net10.0` (`netstandard2.0` for `EricksonLopez.MultiTenancy.Analyzers`).
