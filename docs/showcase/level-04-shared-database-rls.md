# Showcase Level 04: Advanced Pipelines, 6 DB Dialects, SignalR & Analyzers

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level04_AdvancedIntegration/AdvancedIntegrationDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level04_AdvancedIntegration/AdvancedIntegrationDemo.cs)  
> **Packages Covered:** `PostgreSql`, `SqlServer`, `MySql`, `MariaDb`, `Oracle`, `Sqlite`, `AspNetCore` (SignalR & Multi-Plane), `Analyzers`

---

## 1. Overview

Level 04 integrates:
- All **6 relational database dialect packages** (`PostgreSql`, `SqlServer`, `MySql`, `MariaDb`, `Oracle`, `Sqlite`), including 5-Plane RLS (`PostgreSqlMultiPlaneRlsExtensions`, `UnifiedMultiPlaneRlsExtensions`), pipelined read-only RLS batches (`PostgreSqlReadOnlyRlsBatchExtensions`), and startup security diagnostics (`PostgreSqlRolePrivilegeVerifier`, `PostgreSqlRlsDiagnostics`).
- **5-Plane ASP.NET Core & SignalR isolation** (`UseMultiPlaneContext()`, `.RequireExecutionPlane(...)`, `SignalRTenantIsolation`, `MultiTenantSignalRHubFilter`).
- **Compile-time Roslyn Analyzers (`ELMT001`–`ELMT004`)** wired into `EricksonLopez.MultiTenancy.Showcase.csproj` via `OutputItemType="Analyzer" ReferenceOutputAssembly="false"`.
- **Scope Boundary Note**: `NpgsqlConnection.CreateMultiPlaneReadOnlyBatch` and `ExecuteMultiPlaneReadOnlyBatchAsync` require `NpgsqlBatch` directly on `NpgsqlConnection`; `AdvancedIntegrationDemo` exercises all 4 `CreateMultiPlaneReadOnlyBatch` builder overloads and a pre-cancelled `ExecuteMultiPlaneReadOnlyBatchAsync` offline without opening external TCP sockets.

---

## 2. Compiled Showcase Walkthrough (`AdvancedIntegrationDemo.cs`)

```csharp
using System;
using System.Data;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Testing;

var mpContext = MultiPlaneExecutionContext.ForHoldingCompany(
    SeedTenants.AcmeId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

var rlsOpts = new PostgreSqlMultiPlaneRlsOptions
{
    FailClosedOnUnspecifiedPlane = true,
    RejectContaminatedControlPlane = true,
    RequireCompanyInTenantPlane = true
};

// Apply 5-Plane write/read-only RLS + QueryPageMultiPlaneReadOnlyAsync
await using var writeTx = await fakeConn.BeginMultiPlaneWriteTransactionAsync(mpContext, IsolationLevel.ReadCommitted, rlsOpts, ct);
await fakeConn.ApplyMultiPlaneWriteRlsAsync(writeTx, mpContext, options: rlsOpts, cancellationToken: ct);
await writeTx.CommitAsync(ct);

// SignalR isolation groups + caller scope validation
string branchGroup = SignalRTenantIsolation.TenantCompanyBranchGroup(
    SeedTenants.AcmeId, mpContext.CompanyId!.Value, mpContext.BranchId!.Value);
var scopeCheck = await SignalRTenantIsolation.ValidateHubCallerScopeAsync(mpContext, null, requireCompany: true, mpContext.BranchId, ct);
```

---

## 3. Navigation

- **Previous Level:** [Level 03 — Real-World Domain Scenarios](level-03-database-per-tenant.md)
- **Next Level:** [Level 05 — Execution Mechanics & 1:N Holding Jobs](level-05-aspnetcore-integration.md)
