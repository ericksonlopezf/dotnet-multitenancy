# Best Practices & Roslyn Analyzers — EricksonLopez.MultiTenancy

This guide outlines the architectural invariants, security rules, and Roslyn static analyzer diagnostics enforced across the `EricksonLopez.MultiTenancy` (`v3.0.0`) ecosystem.

---

## 1. Roslyn Static Analyzers (`ELMT001`–`ELMT004`)

The `EricksonLopez.MultiTenancy.Analyzers` package (`netstandard2.0`) evaluates consumer C# code during compilation. All four diagnostics ship with a default severity of **`Warning`** (escalating to build-breaking errors automatically in projects with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` or `.editorconfig` `dotnet_diagnostic.ELMT00X.severity = error`).

### [`ELMT001`](rules/elmt001.md): Static Tenant State Analyzer
- **Default Severity:** Warning (`Category: MultiTenancy.Safety`, CodeFix available)
- **Rule:** Scoped tenant state (`ITenantContext`, `ITenantContextAccessor`, `ITenantInfo`, `IMultiPlaneContext`, `ICompanyContext`, `IBranchContext`, `IOrganizationContext`) must never be stored in `static` fields or `static` properties.
- **Why:** Storing request-scoped tenant state in static memory causes cross-request ambient data leakage across concurrent threads.

```csharp
// ❌ BAD: Static field retains tenant context across concurrent requests (Triggers ELMT001)
public class InvoiceService
{
    private static ITenantContext? _staticContext;
}

// ✅ GOOD: Scoped constructor injection
public class InvoiceService
{
    private readonly ITenantContext _tenantContext;

    public InvoiceService(ITenantContext tenantContext)
    {
        _tenantContext = tenantContext;
    }
}
```

---

### [`ELMT002`](rules/elmt002.md): Captive Tenant Context in Singleton / Background Service Analyzer
- **Default Severity:** Warning (`Category: MultiTenancy.Safety`)
- **Rule:** Scoped tenant context types (`ITenantContext`, `ITenantContextAccessor`, `IMultiPlaneContext`, `IOrganizationContext`) must never be captured by `Singleton` services (`AddSingleton`, `TryAddSingleton`, `*Singleton`, `*Cache`, `*MemoryStore`) or long-lived hosted workers (`IHostedService`, `BackgroundService`, `*Worker`), including C# 12 primary constructors.
- **Why:** Capturing a scoped tenant dependency inside a singleton freezes a single scope's context across the lifetime of the application process (or fails `ValidateScopes = true`).

```csharp
// ❌ BAD: Singleton / BackgroundService capturing Scoped ITenantContext (Triggers ELMT002)
public sealed class GlobalReportWorker(ITenantContext tenantContext) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}

// ✅ GOOD: Inject ITenantScopeFactory (or IMultiTenantJobExecutor) and create a scope per unit of work
public sealed class GlobalReportWorker(ITenantScopeFactory scopeFactory) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}
```

---

### [`ELMT003`](rules/elmt003.md): Dapper Query Without Tenant Parameter Analyzer
- **Default Severity:** Warning (`Category: MultiTenancy.Security`, CodeFix available)
- **Rule:** Executing Dapper queries (`QueryAsync`, `QuerySingleOrDefaultAsync`, `ExecuteAsync`, etc.) inside a tenant-aware class without explicit tenant parameters (`CreateTenantParameters()`, `WithTenant(...)`, `WithOrganization(...)`, `CreateMultiPlaneParameters()`, or configured `@TenantId` parameter names) triggers `ELMT003`.
- **Why:** Enforces Layer 1 Defense-in-Depth so developer oversight never omits application-tier SQL filtering.

```csharp
// ❌ BAD: Querying without explicit tenant parameter (Triggers ELMT003)
await connection.QueryAsync<Invoice>(
    "SELECT * FROM invoices WHERE id = @Id",
    new { Id = invoiceId });

// ✅ GOOD: Explicit tenant parameter injection
var parameters = tenantContext.CreateTenantParameters();
parameters.Add("Id", invoiceId);
await connection.QueryAsync<Invoice>(
    "SELECT * FROM invoices WHERE id = @Id AND tenant_id = @TenantId",
    parameters);
```

---

### [`ELMT004`](rules/elmt004.md): Database Superuser Connection String Analyzer
- **Default Severity:** Warning (`Category: MultiTenancy.Security`)
- **Rule:** Connection strings (literals, constants, concatenations, and interpolated strings) must never authenticate using database superuser roles (`postgres`, `sa`, `root`, `rds_superuser`, `azure_pg_admin`, `admin`, `administrator`, `sys`, `system`).
- **Why:** Database superusers and roles with `BYPASSRLS` / `EXEMPT ACCESS POLICY` silently bypass PostgreSQL Row-Level Security and Oracle VPD policies, neutralizing Layer 4 isolation.

```csharp
// ❌ BAD: Superuser bypasses PostgreSQL RLS policies (Triggers ELMT004)
const string BadConn = "Host=db.internal;Database=billing;Username=postgres;Password=secret";

// ✅ GOOD: Least-privilege application runtime role subject to FORCE ROW LEVEL SECURITY
const string SafeConn = "Host=db.internal;Database=billing;Username=app_runtime;Password=secret";
```

---

## 2. Security Best Practices

### Rule 1: Always Implement 4-Layer Defense-in-Depth
Never rely solely on application `WHERE` clauses or solely on database RLS. Combine both:
- **Application Layer:** Explicit `WHERE tenant_id = @TenantId` parameterization (`CreateTenantParameters`) and `RequiredTenant` active-state verification.
- **Database Layer:** PostgreSQL `FORCE ROW LEVEL SECURITY` with transaction-scoped `SET LOCAL` (or SQL Server `SECURITY POLICY`, Oracle `DBMS_RLS` VPD, MySQL/MariaDB `SQL SECURITY INVOKER` function views + triggers, or SQLite DB-per-tenant files).

### Rule 2: Claims Supersede Headers — Fail Closed With `HTTP 409 Conflict` (`ADR-003`, `ADR-008`)
Never allow unauthenticated HTTP headers (`X-Tenant-ID`) to override cryptographically verified JWT claims. When multiple strategies resolve conflicting non-empty tenant identifiers on the same request, `TenantResolutionMiddleware` fails closed immediately by throwing `TenantResolutionConflictException` or emitting **`HTTP 409 Conflict`** Problem Details (`WriteProblemDetailsOnConflict = true`).

### Rule 3: Use Non-Empty Strongly-Typed `TenantId` (`ADR-004`)
Avoid raw `string` or nullable `Guid?` tenant identifiers. Use the `readonly record struct TenantId` (`TenantId.Create`, `TenantId.TryCreate`, `TenantId.From`) so empty GUIDs fail closed at domain boundaries.

### Rule 4: One Isolated Scope Per Tenant in Background Jobs
For non-HTTP workloads (Hangfire, RabbitMQ, Kafka, `BackgroundService`), always open a dedicated scope per tenant via `await using var scope = _scopeFactory.CreateScope(tenant, TenantResolutionSource.BackgroundJob);` or iterate company units via `IMultiTenantJobExecutor.ForEachActiveCompanyAsync(...)`. Never process multiple tenants inside a single `IServiceScope`.
