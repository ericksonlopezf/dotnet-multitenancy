# Showcase Level 11: Comprehensive Public API Coverage Gate Across All 16 Packages

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level11_ComprehensiveApiCoverage/ComprehensiveApiCoverageDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level11_ComprehensiveApiCoverage/ComprehensiveApiCoverageDemo.cs)  
> **Packages Covered:** All 16 `src/` packages (`Abstractions`, `Core`, `Analyzers`, `AspNetCore`, `Authentication`, `Caching`, `Configuration`, `Dapper`, `PostgreSql`, `SqlServer`, `MySql`, `MariaDb`, `Oracle`, `Sqlite`, `OpenTelemetry`, `Testing`)

---

## 1. Overview

Level 11 exercises every secondary overload, converter, filter, route constraint, SignalR hub lifecycle hook, SQL dialect variant, and testing primitive to achieve **100.00% AST method coverage (`240/240`)** on `ShowcaseCoverageScanner` plus complete semantic overload verification:

1. **TenantId & Testing Doubles:** `From`, `Parse`/`TryParse`, `TryCreate`, `ToString(format, provider)`, `TryFormat` (`char`/`byte` spans), `TenantContextBuilder`, `FakeTenantStore<TTenant>`, `FakeTenantResolutionStrategy`, and complete ADO.NET fakes (`FakeDbConnection`, `FakeDbCommand`, `FakeDbDataReader`, `FakeDbTransaction`).
2. **ASP.NET Core, Options & SignalR Hub Filter Lifecycle:** `TenantResolutionMiddleware`, `MultiPlaneContextMiddleware`, `HostNameTenantResolutionStrategyOptions`, `MultiTenantSignalRHubFilter` (`OnConnectedAsync`, `InvokeMethodAsync`, `OnDisconnectedAsync`), `RequireExecutionPlaneFilter`, `RequireTenantFilter`, `TenantRouteConstraint`, and `TenantOptionsCache<TOptions, TTenant>`.
3. **Database Dialect Overloads, `OrganizationRlsOptions` & SQLite Per-Tenant Temp Table:** All `SetDualTenantContextAsync` overloads (verified including the fail-closed `isLocal = true` without transaction guard), `OrganizationRlsOptions` (`MaxAllowedBranchIds`, `EnableTemporaryTableFallback`, `StatementTimeout`, session GUC variables), `OracleVpdExtensions` generic `TConnection` overloads, `Reset*` sync/async overloads, and `SqliteTenantConnectionFactory` (`connectionString: null`).

---

## 2. Compiled Showcase Walkthrough (`ComprehensiveApiCoverageDemo.cs`)

```csharp
using System;
using System.Data;
using System.Threading;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Sqlite;
using EricksonLopez.MultiTenancy.Testing;

// 1. SignalR MultiTenantSignalRHubFilter lifecycle hooks
var hubFilter = new MultiTenantSignalRHubFilter();
await hubFilter.OnConnectedAsync(lifetimeCtx, _ => Task.CompletedTask);
_ = await hubFilter.InvokeMethodAsync(invocationCtx, _ => ValueTask.FromResult<object?>("pong"));
await hubFilter.OnDisconnectedAsync(lifetimeCtx, exception: null, (_, _) => Task.CompletedTask);

// 2. HostNameTenantResolutionStrategyOptions + Dual-tenant & OrganizationRlsOptions PostgreSQL RLS
var hostOptions = new HostNameTenantResolutionStrategyOptions
{
    BaseDomain = "example.com",
    SubdomainIndexFromRight = 0,
    ExtractionPattern = null
};
hostOptions.ExcludedSubdomains.Add("www");

var orgRlsOptions = new OrganizationRlsOptions
{
    MaxAllowedBranchIds = OrganizationRlsOptions.DefaultMaxAllowedBranchIds,
    EnableTemporaryTableFallback = false,
    TemporaryBranchTableName = "temp_allowed_branches",
    UsingBranchTempTableSessionVariable = "app.using_branch_temp_table",
    TenantSessionVariable = "app.current_tenant_id",
    CompanySessionVariable = "app.current_company_id",
    BranchIdsSessionVariable = "app.current_branch_ids",
    AllBranchesSessionVariable = "app.all_branches_allowed",
    BypassRlsSessionVariable = "app.bypass_rls",
    StatementTimeout = TimeSpan.FromSeconds(15)
};
await fakeConn.SetOrganizationRlsContextAsync(fakeTx, orgContext, orgRlsOptions, ct);
await fakeConn.SetDualTenantContextAsync(companyId, tenantId, isLocal: false, transaction: null, cancellationToken: ct);
await fakeConn.SetDualTenantContextAsync(companyId, tenantId, fakeTx, cancellationToken: ct);

// 3. SQLite DB-per-tenant + temp-table session isolation
var sqliteTenant = new TenantInfo(SeedTenants.AcmeId, "acme-corp", connectionString: null, isActive: true);
using var sqliteConn = new SqliteTenantConnectionFactory(sqliteTemplate).CreateConnection(sqliteTenant);
await sqliteConn.OpenAsync(ct);
await sqliteConn.SetTenantContextAsync(tenantContext, cancellationToken: ct);
```

---

## 3. Navigation

- **Previous Level:** [Level 10 — Enterprise Architecture & Testing Harnesses](level-10-enterprise-architecture.md)
- **Back to Hub:** [Repository README](../../README.md)
