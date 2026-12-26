# EricksonLopez.MultiTenancy Cookbook

A comprehensive collection of production-ready, tested, and compilable engineering recipes for the `EricksonLopez.MultiTenancy` suite (`v3.0.0`). Every recipe solves a concrete architectural need utilizing exclusively verified public APIs from [docs/showcase/api-inventory.md](showcase/api-inventory.md).

---

## Table of Contents

1. [Recipe 1: Minimal Multi-Tenant Web API Configuration](#recipe-1-minimal-multi-tenant-web-api-configuration)
2. [Recipe 2: Subdomain / HostName Tenant Resolution](#recipe-2-subdomain--hostname-tenant-resolution)
3. [Recipe 3: URL Route Segment Tenant Resolution](#recipe-3-url-route-segment-tenant-resolution)
4. [Recipe 4: Base Path Prefix (BasePath) Tenant Resolution](#recipe-4-base-path-prefix-basepath-tenant-resolution)
5. [Recipe 5: Authenticated User JWT Claims Tenant Resolution](#recipe-5-authenticated-user-jwt-claims-tenant-resolution)
6. [Recipe 6: Internal Gateway Header Resolution with Shared Secret](#recipe-6-internal-gateway-header-resolution-with-shared-secret)
7. [Recipe 7: Safe SQL Parameterization with Dapper and Leak Prevention](#recipe-7-safe-sql-parameterization-with-dapper-and-leak-prevention)
8. [Recipe 8: Transactional Isolation with PostgreSQL RLS (`SET LOCAL`)](#recipe-8-transactional-isolation-with-postgresql-rls-set-local)
9. [Recipe 9: Isolation with Microsoft SQL Server (`SESSION_CONTEXT`)](#recipe-9-isolation-with-microsoft-sql-server-session_context)
10. [Recipe 10: Isolation with MySQL and MariaDB using Session Variables](#recipe-10-isolation-with-mysql-and-mariadb-using-session-variables)
11. [Recipe 11: Isolation with Oracle Virtual Private Database (VPD)](#recipe-11-isolation-with-oracle-virtual-private-database-vpd)
12. [Recipe 12: Database-per-Tenant Pattern with SQLite](#recipe-12-database-per-tenant-pattern-with-sqlite)
13. [Recipe 13: Isolated Background Job Execution with `ITenantScopeFactory`](#recipe-13-isolated-background-job-execution-with-itenantscopefactory)
14. [Recipe 14: Per-Tenant Segmented Options Pattern (`AddPerTenantOptions`)](#recipe-14-per-tenant-segmented-options-pattern-addpertenantoptions)
15. [Recipe 15: In-Memory Tenant Metadata Cache (`AddCachedTenantStore`)](#recipe-15-in-memory-tenant-metadata-cache-addcachedtenantstore)
16. [Recipe 16: Distributed Tracing and Metrics with OpenTelemetry](#recipe-16-distributed-tracing-and-metrics-with-opentelemetry)
17. [Recipe 17: Multi-Tenancy Subsystem Health Verification](#recipe-17-multi-tenancy-subsystem-health-verification)
18. [Recipe 18: Unit Testing Harness with Test Doubles (`TenantContextBuilder`)](#recipe-18-unit-testing-harness-with-test-doubles-tenantcontextbuilder)
19. [Recipe 19: Fail-Closed Resolution Conflict Detection (ADR-008)](#recipe-19-fail-closed-resolution-conflict-detection-adr-008)
20. [Recipe 20: Complete Corporate Hierarchy (Tenant + Company + Branch)](#recipe-20-complete-corporate-hierarchy-tenant--company--branch)
21. [Recipe 21: 5-Plane Execution Context Isolation & Endpoint Guarding](#recipe-21-5-plane-execution-context-isolation--endpoint-guarding)
22. [Recipe 22: 1:N Holding Batch Jobs with `MultiTenantJobExecutor`](#recipe-22-1n-holding-batch-jobs-with-multitenantjobexecutor)
23. [Recipe 23: Fail-Closed Distributed Cache Partitioning (`IDistributedCache`)](#recipe-23-fail-closed-distributed-cache-partitioning-idistributedcache)
24. [Recipe 24: Pipelined PostgreSQL Read-Only RLS Queries & Role Verification](#recipe-24-pipelined-postgresql-read-only-rls-queries--role-verification)

---

## Recipe 1: Minimal Multi-Tenant Web API Configuration

### Problem
You need to configure an ASP.NET Core API that resolves the tenant for every incoming HTTP request, securely injects it into endpoint handlers and controllers, and rejects unauthenticated or unresolved requests.

### Solution
Use `AddMultiTenancy()`, `AddAspNetCoreMultiTenancy()`, `AddInMemoryTenantStore<TenantInfo>()`, `app.UseMultiTenancy()`, and the `.RequireTenant()` endpoint filter.

### Complete Code
```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

// 1. Service registration
builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();
builder.Services.AddInMemoryTenantStore<TenantInfo>(store =>
{
    var acmeId = TenantId.Create("11111111-1111-1111-1111-111111111111");
    store.AddOrUpdate(new TenantInfo(acmeId, "acme-corp", isActive: true));
});

var app = builder.Build();

// 2. Middleware pipeline activation
app.UseMultiTenancy();

// 3. Protected endpoint requiring resolved tenant
app.MapGet("/api/tenant-profile", (ITenantContext tenantContext) =>
{
    var tenant = tenantContext.RequiredTenant;
    return Results.Ok(new
    {
        tenant.Id,
        tenant.Name,
        tenant.IsActive,
        ResolutionSource = tenantContext.Source.ToString()
    });
}).RequireTenant();

app.Run();
```

### Explanation
- `AddMultiTenancy()` registers `ITenantContextAccessor` (Scoped), `ITenantContext` (Scoped), and `ITenantScopeFactory` (Singleton).
- `AddAspNetCoreMultiTenancy()` registers default HTTP resolution strategies and `TenantResolutionMiddleware`.
- `.RequireTenant()` attaches `RequireTenantFilter`, returning HTTP `401 Unauthorized` when unresolved or `403 Forbidden` when the resolved tenant is inactive.

### Best Practices
- Always place `app.UseMultiTenancy()` after routing/authentication and before endpoint execution.
- Protect sensitive endpoints with `.RequireTenant()` instead of duplicating manual `if (!context.IsResolved)` guards.

### Common Pitfalls
- Accessing `tenantContext.RequiredTenant` on unprotected endpoints (or endpoints marked with `.AllowAnonymousTenant()`) without checking `tenantContext.IsResolved`, which throws `TenantNotFoundException`.

---

## Recipe 2: Subdomain / HostName Tenant Resolution

### Problem
Clients access the application via dedicated subdomains (e.g., `acme.app.example.com`), and the system must extract the subdomain and map it to the corresponding `TenantId`.

### Solution
Register `AddHostNameTenantStrategy()` and configure an `ITenantLookupStore` supporting identifier lookups.

### Complete Code
```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();

// Enable HostName / Subdomain resolution strategy
builder.Services.AddHostNameTenantStrategy(options =>
{
    options.BaseDomain = "app.example.com";
    options.ExcludedSubdomains.Add("www");
    options.ExcludedSubdomains.Add("api");
});

builder.Services.AddInMemoryTenantStore<TenantInfo>(store =>
{
    store.AddOrUpdate(new TenantInfo(
        TenantId.Create("11111111-1111-1111-1111-111111111111"),
        "acme",
        isActive: true));
});

var app = builder.Build();
app.UseMultiTenancy();
app.MapGet("/api/ping", (ITenantContext ctx) => Results.Ok(new { Tenant = ctx.RequiredTenant.Name })).RequireTenant();
app.Run();
```

### Explanation
`HostNameTenantResolutionStrategy` extracts the tenant label from `HttpContext.Request.Host` (respecting `BaseDomain` and `ExcludedSubdomains`) and queries `ITenantLookupStore.GetTenantByIdentifierAsync()` to resolve the `TenantId`.

### Best Practices
- Configure reverse proxies (NGINX, Cloudflare, Azure Front Door) and ASP.NET Core `ForwardedHeadersMiddleware` carefully so `Host` is never spoofed by untrusted callers.

### Common Pitfalls
- Registering a custom `ITenantStore` that omits `ITenantLookupStore`, which prevents slug-to-GUID resolution for subdomain names.

---

## Recipe 3: URL Route Segment Tenant Resolution

### Problem
The API exposes route-partitioned URLs such as `/api/tenants/{tenantId}/invoices` and needs to extract and validate the tenant identifier automatically.

### Solution
Register `AddRouteTenantStrategy("tenantId")` and optionally `AddTenantRouteConstraint("tenant")` for strict route matching.

### Complete Code
```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();
builder.Services.AddRouteTenantStrategy("tenantId");
builder.Services.AddTenantRouteConstraint("tenant");

builder.Services.AddInMemoryTenantStore<TenantInfo>(store =>
{
    var id = TenantId.Create("11111111-1111-1111-1111-111111111111");
    store.AddOrUpdate(new TenantInfo(id, "acme", isActive: true));
});

var app = builder.Build();
app.UseRouting();
app.UseMultiTenancy();

app.MapGet("/api/tenants/{tenantId:tenant}/invoices", (ITenantContext context) =>
{
    return Results.Ok(new { Message = $"Invoices for {context.RequiredTenant.Name}" });
}).RequireTenant();

app.Run();
```

### Explanation
`RouteTenantResolutionStrategy` extracts the route value from `HttpContext.GetRouteData().Values["tenantId"]`, parses it via `TenantId.TryCreate`, or resolves it by identifier via `ITenantLookupStore`.

### Best Practices
- Standardize on one route parameter name across endpoints and pair it with `TenantRouteConstraint` to fail fast at routing time for malformed identifiers.

### Common Pitfalls
- Placing `app.UseMultiTenancy()` before `app.UseRouting()`, leaving route values empty when the middleware inspects the request.

---

## Recipe 4: Base Path Prefix (BasePath) Tenant Resolution

### Problem
Client applications issue requests where the first URL path segment represents the tenant slug (e.g., `/acme-corp/api/v1/orders`).

### Solution
Use `AddBasePathStrategy(segmentIndex: 0)`.

### Complete Code
```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();

// Segment 0: /{tenant}/api/...
builder.Services.AddBasePathStrategy(segmentIndex: 0);

builder.Services.AddInMemoryTenantStore<TenantInfo>(store =>
{
    store.AddOrUpdate(new TenantInfo(
        TenantId.Create("11111111-1111-1111-1111-111111111111"),
        "acme-corp",
        isActive: true));
});

var app = builder.Build();
app.UseMultiTenancy();

app.MapGet("/{tenant}/api/v1/orders", (ITenantContext context) =>
{
    return Results.Ok(new { Tenant = context.RequiredTenant.Name });
}).RequireTenant();

app.Run();
```

### Explanation
`BasePathTenantResolutionStrategy` reads segment `segmentIndex` from `Request.Path` and looks up the tenant identifier via `ITenantLookupStore`.

### Best Practices
- Keep system endpoints (`/health`, `/metrics`, `/openapi`) clearly separated or mark them with `.AllowAnonymousTenant()` so path probes do not look up health routes as tenant slugs.

### Common Pitfalls
- Choosing `segmentIndex: 0` when endpoints live behind a static `/api/{tenant}/...` prefix instead of setting `segmentIndex: 1`.

---

## Recipe 5: Authenticated User JWT Claims Tenant Resolution

### Problem
The architecture uses OAuth2/OIDC JWT tokens where the tenant identity is securely embedded within a signed claim (`tenant_id`).

### Solution
Configure JWT bearer authentication and call `AddAspNetCoreMultiTenancy()`, which enables `ClaimTenantResolutionStrategy` at highest precedence (`TenantResolutionSource.JwtClaim`).

### Complete Code
```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services.AddAuthorization();
builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();

var app = builder.Build();

app.UseAuthentication(); // 1. Validate JWT and populate ClaimsPrincipal
app.UseMultiTenancy();   // 2. Resolve TenantId from signed claim (Priority 1)
app.UseAuthorization();  // 3. Enforce authorization policies

app.MapGet("/api/me", (ITenantContext context) =>
{
    return Results.Ok(new { Tenant = context.RequiredTenant.Name });
}).RequireTenant();

app.Run();
```

### Explanation
When authenticated, `ClaimTenantResolutionStrategy` inspects the signed `ClaimsPrincipal` (`tenant_id` or configured `TenantClaimType`). Signed claims take strict precedence and trigger conflict rejection if an untrusted header or route attempts to override the tenant (ADR-003, ADR-008).

### Best Practices
- Always register `app.UseAuthentication()` strictly before `app.UseMultiTenancy()`, and leave `ValidateAuthenticatedPrincipalTenantClaim = true` enabled.

### Common Pitfalls
- Registering `UseMultiTenancy()` before `UseAuthentication()`, causing `HttpContext.User` to appear unauthenticated when strategies run.

---

## Recipe 6: Internal Gateway Header Resolution with Shared Secret

### Problem
An upstream API Gateway terminates external TLS, authenticates callers, and forwards requests with an internal `X-Tenant-ID` header. External clients must not be able to spoof this header.

### Solution
Use `AddInternalHeaderTenantResolution(expectedSharedSecret)` loaded from secure configuration or secret management so `InternalGatewayHeaderTenantResolutionStrategy` validates `X-Gateway-Secret` in constant time.

### Complete Code
```csharp
using System;
using EricksonLopez.MultiTenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();

// Load gateway shared secret from Vault / KMS / environment configuration (never hardcode!)
string gatewaySecret = builder.Configuration["Gateway:SharedSecret"]
    ?? throw new InvalidOperationException("Gateway:SharedSecret configuration value is required.");

builder.Services.AddInternalHeaderTenantResolution(
    expectedSharedSecret: gatewaySecret,
    headerName: "X-Tenant-ID",
    secretHeaderName: "X-Gateway-Secret");

var app = builder.Build();
app.UseMultiTenancy();
app.MapGet("/api/data", (ITenantContext ctx) => Results.Ok(new { Tenant = ctx.RequiredTenant.Name })).RequireTenant();
app.Run();
```

### Explanation
`InternalGatewayHeaderTenantResolutionStrategy` uses fixed-time comparison (`CryptographicOperations.FixedTimeEquals`) on UTF-8 bytes of `X-Gateway-Secret` before accepting `X-Tenant-ID`. If the secret is absent or invalid, the header is ignored cleanly.

### Best Practices
- Inject `expectedSharedSecret` exclusively via secrets managers or Kubernetes Secrets, and pair with network policies restricting ingress to the gateway CIDR.

### Common Pitfalls
- Hardcoding static placeholder strings directly in source control or allowing unauthenticated internet traffic to reach backend pods with header-trust enabled.

---

## Recipe 7: Safe SQL Parameterization with Dapper and Leak Prevention

### Problem
You execute raw SQL queries with Dapper on a shared multi-tenant relational database and must guarantee that every statement binds `@TenantId` as `DbType.Guid` and satisfies `ELMT003`.

### Solution
Use `CreateTenantParameters()` or `WithTenant()` from `EricksonLopez.MultiTenancy.Dapper` and pass `new CommandDefinition(...)` inline to Dapper extension methods.

### Complete Code
```csharp
using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public sealed record InvoiceRecord(Guid Id, TenantId TenantId, decimal Amount);

public sealed class InvoiceRepository
{
    private readonly DbConnection _connection;
    private readonly ITenantContext _tenantContext;

    public InvoiceRepository(DbConnection connection, ITenantContext tenantContext)
    {
        _connection = connection;
        _tenantContext = tenantContext;
    }

    public async Task<InvoiceRecord?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        // Creates DynamicParameters with @TenantId strictly typed as DbType.Guid
        var parameters = _tenantContext.CreateTenantParameters();
        parameters.Add("Id", id, DbType.Guid);

        const string sql = "SELECT id, tenant_id AS TenantId, amount FROM invoices WHERE id = @Id AND tenant_id = @TenantId";
        return await _connection.QuerySingleOrDefaultAsync<InvoiceRecord>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));
    }
}
```

### Explanation
`CreateTenantParameters()` reads `_tenantContext.RequiredTenant.Id.Value` (failing closed if unresolved/inactive) and binds `@TenantId` as `DbType.Guid`. Passing `new CommandDefinition(...)` inline ensures `DapperWithoutTenantAnalyzer` (`ELMT003`) can prove tenant parameterization statically.

### Best Practices
- Pair `EricksonLopez.MultiTenancy.Dapper` with `EricksonLopez.MultiTenancy.Analyzers` and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` so un-scoped SQL fails the build.

### Common Pitfalls
- Assigning `var cmd = new CommandDefinition(sql, parameters)` to an intermediate local variable before calling Dapper, which hides the parameter source from `ELMT003` dataflow analysis, or concatenating tenant IDs into raw SQL strings.

---

## Recipe 8: Transactional Isolation with PostgreSQL RLS (`SET LOCAL`)

### Problem
In PostgreSQL behind connection pooling (e.g., PgBouncer / Npgsql), tables enforce Row Level Security (`FORCE ROW LEVEL SECURITY`). You must set `app.current_tenant_id` without risking session leaks across pooled connections.

### Solution
Use `PostgreSqlRlsExtensions.BeginTenantTransactionAsync()` to begin a transaction and execute `SELECT set_config('app.current_tenant_id', @TenantId, true)` atomically.

### Complete Code
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.PostgreSql;

public static class PostgreSqlOrderService
{
    public static async Task ExecuteOrderWorkflowAsync(
        DbConnection connection,
        ITenantContext tenantContext,
        CancellationToken ct = default)
    {
        // 1. Open transaction and apply transaction-local GUC via set_config(..., true)
        await using var transaction = await connection.BeginTenantTransactionAsync(
            tenantContext,
            IsolationLevel.ReadCommitted,
            PostgreSqlRlsExtensions.DefaultTenantSessionVariable,
            ct);

        // 2. Database enforces RLS policies using current_setting('app.current_tenant_id', true)
        _ = await connection.QueryAsync<int>(
            new CommandDefinition("SELECT count(*) FROM invoices", transaction: transaction, cancellationToken: ct));

        // 3. Commit automatically clears all SET LOCAL settings before connection returns to pool
        await transaction.CommitAsync(ct);
    }
}
```

### Explanation
Using `is_local = true` (`SET LOCAL`) scopes PostgreSQL GUC variables strictly to the active transaction. On `COMMIT`, `ROLLBACK`, or disposal, PostgreSQL automatically clears the variable regardless of connection pooling state (ADR-009).

### Best Practices
- Apply `ALTER TABLE <table> ENABLE ROW LEVEL SECURITY; ALTER TABLE <table> FORCE ROW LEVEL SECURITY;` and always connect using a `NOSUPERUSER NOBYPASSRLS` application role.

### Common Pitfalls
- Issuing session-wide `SET app.current_tenant_id = ...` (`isLocal = false`) on pooled connections, or connecting with `User Id=postgres` which `ELMT004` flags because superusers bypass RLS unless forced.

---

## Recipe 9: Isolation with Microsoft SQL Server (`SESSION_CONTEXT`)

### Problem
You are targeting Microsoft SQL Server or Azure SQL Database with security predicate policies reading `SESSION_CONTEXT(N'TenantId')`.

### Solution
Use `SqlServerSessionContextExtensions.BeginTenantTransactionAsync()` to open a fail-closed `TenantSessionTransaction` wrapper that binds `sp_set_session_context` and automatically resets `SESSION_CONTEXT` (or severs the connection) upon disposal.

### Complete Code
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.SqlServer;

public static class SqlServerService
{
    public static async Task RunScopedWorkAsync(
        DbConnection connection,
        ITenantContext tenantContext,
        CancellationToken ct = default)
    {
        // Opens transaction, calls sp_set_session_context, and wraps cleanup safely
        await using var transaction = await connection.BeginTenantTransactionAsync(
            tenantContext,
            IsolationLevel.ReadCommitted,
            SqlServerSessionContextExtensions.DefaultTenantSessionKey,
            readOnly: false,
            cancellationToken: ct);

        _ = await connection.QueryAsync<int>(
            new CommandDefinition("SELECT count(*) FROM invoices", transaction: transaction, cancellationToken: ct));

        await transaction.CommitAsync(ct);
    }
}
```

### Explanation
Because SQL Server `SESSION_CONTEXT` lives at connection-session scope, `BeginTenantTransactionAsync` wraps the underlying `DbTransaction`. Disposing the wrapper deterministically invokes `sp_set_session_context @key, NULL` — or immediately closes the physical socket if the reset fails (`ADR-009`).

### Best Practices
- Keep `readOnly: false` unless intentionally pinning a dedicated non-pooled single-use connection; `read_only = 1` prevents `sp_set_session_context` from clearing the key before returning the connection to the pool.

### Common Pitfalls
- Passing `readOnly: true` on pooled connections or manually unwrapping `UnwrapTenantTransaction()` and returning a connection to the pool without resetting `SESSION_CONTEXT`.

---

## Recipe 10: Isolation with MySQL and MariaDB using Session Variables

### Problem
You need session variable isolation (`@app_tenant_id`) with view/trigger enforcement in shared MySQL or MariaDB databases.

### Solution
Use `MySqlTenantExtensions` or `MariaDbTenantExtensions` (`BeginTenantTransactionAsync`, `SetTenantSessionVariableAsync`, `ResetTenantSessionVariableAsync`).

### Complete Code
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.MySql;

public static class MySqlService
{
    public static async Task ExecuteAsync(DbConnection connection, ITenantContext tenantContext, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTenantTransactionAsync(
            tenantContext,
            IsolationLevel.ReadCommitted,
            MySqlTenantExtensions.DefaultTenantVariableName,
            ct);

        _ = await connection.QueryAsync<int>(
            new CommandDefinition("SELECT count(*) FROM invoices", transaction: transaction, cancellationToken: ct));

        await transaction.CommitAsync(ct);
    }
}
```

### Explanation
`BeginTenantTransactionAsync` assigns `@app_tenant_id` using regex-validated variable names and parameterized SQL, returning a fail-closed `MySqlTenantSessionTransaction` (or `MariaDbTenantSessionTransaction`) that nulls `@app_tenant_id` on dispose.

### Best Practices
- Pair user variables with `SQL SECURITY INVOKER` views (`WITH CASCADED CHECK OPTION`) and `BEFORE INSERT/UPDATE` triggers, plus explicit `WHERE tenant_id = @TenantId` Dapper bindings.

### Common Pitfalls
- Assuming `@app_tenant_id` provides engine-native table RLS in MySQL/MariaDB; unlike PostgreSQL, MySQL/MariaDB require invoker views and application-layer SQL filtering (`WithTenant`) together.

---

## Recipe 11: Isolation with Oracle Virtual Private Database (VPD)

### Problem
You must integrate with Oracle Virtual Private Database (VPD) using `DBMS_SESSION.SET_IDENTIFIER` (`SYS_CONTEXT('USERENV', 'CLIENT_IDENTIFIER')`) to enforce tenant security policies.

### Solution
Use `OracleVpdExtensions.BeginTenantTransactionAsync()`, which supports both `DbConnection` and generic `TConnection` overloads.

### Complete Code
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Oracle;

public static class OracleService
{
    public static async Task ExecuteAsync(DbConnection connection, ITenantContext tenantContext, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTenantTransactionAsync(
            tenantContext,
            IsolationLevel.ReadCommitted,
            setClientIdProperty: true,
            cancellationToken: ct);

        _ = await connection.QueryAsync<int>(
            new CommandDefinition("SELECT count(*) FROM invoices", transaction: transaction, cancellationToken: ct));

        await transaction.CommitAsync(ct);
    }
}
```

### Explanation
`OracleVpdExtensions` binds the 36-character tenant UUID (strictly below `OracleVpdExtensions.MaxClientIdentifierBytes = 64`) to `DBMS_SESSION.SET_IDENTIFIER` and clears it via `DBMS_SESSION.CLEAR_IDENTIFIER` on wrapper disposal (closing the connection if clearing fails).

### Best Practices
- Keep tenant identifiers compact (`Guid` strings or normalized keys `<= 64` UTF-8 bytes) and verify `OracleVpdExtensions.MaxClientIdentifierBytes` when calling `SetTenantVpdIdentifierAsync` with custom strings.

### Common Pitfalls
- Enabling `IsAotCompatible=true` in applications consuming `Oracle.ManagedDataAccess.Core`, which is upstream driver-limited for Native AOT trimming (`SqlServer` and `Oracle` explicitly set `IsAotCompatible=false`).

---

## Recipe 12: Database-per-Tenant Pattern with SQLite

### Problem
Each tenant requires an isolated physical SQLite database file (e.g., `tenants/{TenantId}_{Name}.db`) or edge-node partitioning.

### Solution
Register and inject `ISqliteTenantConnectionFactory` backed by `SqliteTenantConnectionFactory`.

### Complete Code
```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Sqlite;
using Microsoft.Extensions.DependencyInjection;

public static class DatabasePerTenantDemo
{
    public static void Configure(IServiceCollection services)
    {
        services.AddSingleton<ISqliteTenantConnectionFactory>(_ =>
            new SqliteTenantConnectionFactory("Data Source=tenants/{TenantId}_{Name}.db;Pooling=False"));
    }

    public static void OpenTenantDatabase(ISqliteTenantConnectionFactory factory, ITenantInfo tenant)
    {
        // Validates path traversal, replaces tokens, and creates parent directory if absent
        string connStr = factory.BuildConnectionString(tenant);
        using var connection = factory.CreateConnection(tenant);
        connection.Open();
        _ = connStr;
    }
}
```

### Explanation
`SqliteTenantConnectionFactory` sanitizes `{TenantId}` and `{Name}` tokens against path traversal (`..`, slashes), ensures target directories exist, and constructs a valid `SqliteConnection` (`SqliteTenantExtensions` also offers `temp._current_tenant` scoping for shared SQLite test DBs).

### Best Practices
- Ensure `tenant.Name` is validated and set `Pooling=False` during ephemeral file migrations or tests so file locks release immediately on disposal.

### Common Pitfalls
- Leaving a non-SQLite PostgreSQL/SQL Server `ConnectionString` on `ITenantInfo` when calling `SqliteTenantConnectionFactory.BuildConnectionString(tenant)`, because `tenant.ConnectionString` overrides the template and fails `SqliteConnectionStringBuilder` keyword validation.

---

## Recipe 13: Isolated Background Job Execution with `ITenantScopeFactory`

### Problem
A background worker (`IHostedService`, Hangfire job, or queue consumer) executes work for specific tenants asynchronously outside an HTTP request.

### Solution
Inject `ITenantScopeFactory` and wrap execution inside `await using var scope = scopeFactory.CreateScope(tenant, TenantResolutionSource.BackgroundJob)`.

### Complete Code
```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public sealed class BackgroundInvoiceWorker
{
    private readonly ITenantStore _store;
    private readonly ITenantScopeFactory _scopeFactory;

    public BackgroundInvoiceWorker(ITenantStore store, ITenantScopeFactory scopeFactory)
    {
        _store = store;
        _scopeFactory = scopeFactory;
    }

    public async Task ProcessInvoicesAsync(TenantId targetTenantId, CancellationToken ct)
    {
        var storeResult = await _store.GetTenantAsync(targetTenantId, ct);
        if (!storeResult.IsSuccess || !storeResult.Value.IsActive)
        {
            return;
        }

        await using var scope = _scopeFactory.CreateScope(storeResult.Value, TenantResolutionSource.BackgroundJob);
        var repository = scope.ServiceProvider.GetRequiredService<InvoiceRepository>();
        _ = await repository.GetByIdAsync(Guid.NewGuid(), ct);
    }
}
```

### Explanation
`DefaultTenantScopeFactory.CreateScope` instantiates an isolated `IServiceScope`, initializes its write-once `ITenantContextAccessor`, and pushes a lexical `AmbientTenantContextHolder` frame that deterministically restores the prior state on `DisposeAsync`.

### Best Practices
- Never capture scoped services in a `Singleton` `BackgroundService` constructor (`ELMT002`); always inject `ITenantScopeFactory` and resolve scoped repositories inside `scope.ServiceProvider`.

### Common Pitfalls
- Spawning un-awaited background fire-and-forget tasks from an HTTP handler where the parent HTTP `IServiceScope` disposes mid-execution; always resolve a new `ITenantScope` inside the worker body.

---

## Recipe 14: Per-Tenant Segmented Options Pattern (`AddPerTenantOptions`)

### Problem
Different tenants require distinct runtime options (currency, quota limits, theme settings) resolved via `IOptionsMonitor<T>` or `IOptionsSnapshot<T>`.

### Solution
Register `AddPerTenantOptions<TOptions, TTenant>()` with `TenantOptionsCacheOptions` to enforce bounded cache capacity (`MaxCapacity`).

### Complete Code
```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();

builder.Services.AddPerTenantOptions<CompanyBillingOptions, TenantInfo>(
    cacheOptions =>
    {
        cacheOptions.MaxCapacity = 2_000;
        cacheOptions.ThrowOnMissingTenant = true;
    },
    (options, tenant) =>
    {
        if (tenant.Properties.TryGetValue("Currency", out var curr))
        {
            options.Currency = curr;
        }
    });

var app = builder.Build();
app.UseMultiTenancy();

app.MapGet("/api/billing-options", (IOptionsMonitor<CompanyBillingOptions> options) =>
{
    return Results.Ok(options.CurrentValue);
}).RequireTenant();

app.Run();

public sealed class CompanyBillingOptions
{
    public string Currency { get; set; } = "USD";
    public int MaxUsers { get; set; } = 50;
}
```

### Explanation
`TenantOptionsCache<TOptions, TTenant>` partitions `IOptionsMonitorCache<TOptions>` entries by `TenantId` while bounding cache memory growth with `MaxCapacity`.

### Best Practices
- Set `ThrowOnMissingTenant = true` when options should never fall back silently to anonymous defaults, and call `TenantOptionsCache<,>.TryRemove(tenantId)` on tenant configuration updates.

### Common Pitfalls
- Injecting `IOptions<TOptions>` instead of `IOptionsMonitor<TOptions>` or `IOptionsSnapshot<TOptions>`, because `IOptions<T>` resolves once as a Singleton without re-evaluating per-tenant scopes.

---

## Recipe 15: In-Memory Tenant Metadata Cache (`AddCachedTenantStore`)

### Problem
Your authoritative tenant store (`PostgreSqlTenantStore` or `HttpRemoteTenantStore`) incurs excessive I/O latency under high request throughput.

### Solution
Decorate the registered store with `AddCachedTenantStore<TenantInfo>()` and invalidate explicitly on metadata updates.

### Complete Code
```csharp
using System;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Stores;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMultiTenancy();
builder.Services.AddMemoryCache();

// 1. Base backing store (e.g., PostgreSQL or HTTP remote store)
builder.Services.AddInMemoryTenantStore<TenantInfo>();

// 2. Cached decorator with negative caching and size limits
builder.Services.AddCachedTenantStore<TenantInfo>(options =>
{
    options.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15);
    options.SlidingExpiration = TimeSpan.FromMinutes(5);
    options.EnableNegativeCaching = true;
    options.NegativeCacheExpirationRelativeToNow = TimeSpan.FromSeconds(30);
    options.EntrySize = 1;
});
```

### Explanation
`CachedTenantStore<TTenant>` caches both `GetTenantAsync(TenantId)` and `GetTenantByIdentifierAsync(string)` hits (plus optional negative misses to blunt DoS floods against invalid tenant IDs) and exposes `Invalidate(TenantId)` and `InvalidateByIdentifier(string)`.

### Best Practices
- Always register `services.AddMemoryCache()` before calling `AddCachedTenantStore`, and keep `NegativeCacheExpirationRelativeToNow` short (`15-60s`) so newly provisioned tenants become visible promptly.

### Common Pitfalls
- Setting `EntrySize` when `MemoryCacheOptions.SizeLimit` is configured without verifying unit proportions, or forgetting to call `Invalidate(tenantId)` after deactivating a tenant (delaying suspension enforcement until TTL expiration).

---

## Recipe 16: Distributed Tracing and Metrics with OpenTelemetry

### Problem
You need to correlate distributed traces and Prometheus/OTLP metrics across tenants while preventing inadvertent PII/tenant leakage to untrusted external services.

### Solution
Call `AddMultiTenancyOpenTelemetry()`, register `TenantActivitySource.ActivitySourceName` and `TenantMetrics.MeterName`, use `ITenantTraceEnricher.Enrich(tenantContext)`, and invoke `SetTenantBaggage()` strictly across trusted internal hops.

### Complete Code
```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.OpenTelemetry;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMultiTenancy();
builder.Services.AddMultiTenancyOpenTelemetry();

builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource(TenantActivitySource.ActivitySourceName)
        .AddAspNetCoreInstrumentation())
    .WithMetrics(metrics => metrics
        .AddMeter(TenantMetrics.MeterName));
```

### Explanation
`TenantActivityExtensions` tags active `Activity` spans with `tenant.id`, `tenant.name`, `tenant.source`, and `tenant.is_active` using `TenantActivityTags`, while `TenantMetrics` tracks `tenant.resolution.total`, `tenant.resolution.duration`, `tenant.resolution.failures`, and `tenant.resolution.conflicts`.

### Best Practices
- Avoid putting high-cardinality `tenant.id` values as metric dimension tags across thousands of tenants; keep tenant IDs on trace spans/logs and low-cardinality strategy names on metrics.

### Common Pitfalls
- Calling `activity.SetTenantBaggage(tenantId)` globally for all HTTP calls instead of only internal service-to-service boundaries, which leaks `baggage: tenant.id=...` headers to third-party webhooks/APIs.

---

## Recipe 17: Multi-Tenancy Subsystem Health Verification

### Problem
Container orchestrators (Kubernetes readiness/liveness probes) need to verify that the backing tenant store responds cleanly via `/health`.

### Solution
Configure `AddMultiTenancyHealthCheck()` with a custom `StoreProbe` delegate and `MultiTenancyHealthCheckOptions`.

### Complete Code
```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMultiTenancy();
builder.Services.AddMultiTenancyHealthCheck(options =>
{
    options.FailureStatus = HealthStatus.Degraded;
    options.IncludeDiagnosticData = true;
    options.StoreProbe = async (store, ct) =>
    {
        var result = await store.GetTenantAsync(TenantId.Create("11111111-1111-1111-1111-111111111111"), ct);
        return result.IsSuccess;
    };
});
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapHealthChecks("/health");
app.Run();
```

### Explanation
`MultiTenancyHealthCheck` invokes `StoreProbe` inside a bounded check, reporting `Healthy`, `Degraded`, or `Unhealthy` along with optional diagnostic metadata when `IncludeDiagnosticData` is enabled.

### Best Practices
- Use a lightweight read-only probe query (`SELECT 1` or cached sentinel tenant) and set `FailureStatus = HealthStatus.Degraded` for readiness vs `Unhealthy` for critical dependencies.

### Common Pitfalls
- Attaching `IncludeDiagnosticData = true` on unauthenticated public `/health` endpoints without filtering sensitive store error details at the network edge.

---

## Recipe 18: Unit Testing Harness with Test Doubles (`TenantContextBuilder`)

### Problem
You need deterministic, fast, Docker-free unit tests for repositories, endpoint filters, and domain handlers.

### Solution
Use `TenantContextBuilder`, `MultiPlaneContextBuilder`, and `FakeDbConnection` from `EricksonLopez.MultiTenancy.Testing`.

### Complete Code
```csharp
using System;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Testing;

public static class InvoiceRepositoryTestHarness
{
    public static async Task VerifyRepositoryScopeAsync()
    {
        var tenantId = TenantId.NewId();
        TestTenantContext context = new TenantContextBuilder()
            .WithId(tenantId)
            .WithName("acme-test")
            .WithActive(true)
            .BuildContext();

        using var fakeConn = new FakeDbConnection();
        var repo = new InvoiceRepository(fakeConn, context);

        _ = await repo.GetByIdAsync(Guid.NewGuid());
        if (fakeConn.Commands.Count != 1)
        {
            throw new InvalidOperationException("Expected exactly 1 parameterized SQL command.");
        }
    }
}
```

### Explanation
`TenantContextBuilder` builds active or inactive `TestTenantContext` doubles cleanly, while `FakeDbConnection` captures executed `FakeDbCommand` statements and bound parameters without opening network sockets.

### Best Practices
- Assert both SQL command counts AND `@TenantId` parameter values on `fakeConn.Commands[0].Parameters` to prove fail-closed parameterization in unit suites.

### Common Pitfalls
- Calling `.AsInactive()` on `TenantContextBuilder` and asserting `IsResolved == true`: an inactive tenant intentionally marks `IsResolved == false` and throws `TenantInactiveException` when accessing `RequiredTenant`.

---

## Recipe 19: Fail-Closed Resolution Conflict Detection (ADR-008)

### Problem
Detect and block tenant spoofing attacks where a client sends conflicting tenant identifiers across headers, tokens, subdomains, or route segments.

### Solution
`TenantResolutionMiddleware` evaluates **every** registered strategy without short-circuiting and fails closed with `TenantResolutionConflictException` (or HTTP `409 Conflict` ProblemDetails when `WriteProblemDetailsOnConflict = true`).

### Complete Code
```csharp
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

public static class ConflictDetectionDemo
{
    public static async Task RunAsync()
    {
        var store = new FakeTenantStore();
        var accessor = new ScopedTenantContextAccessor();

        var strat1 = new FakeTenantResolutionStrategy(TenantId.NewId(), "JwtClaim");
        var strat2 = new FakeTenantResolutionStrategy(TenantId.NewId(), "Header");

        var middleware = new TenantResolutionMiddleware(
            _ => Task.CompletedTask,
            NullLogger<TenantResolutionMiddleware>.Instance);

        var httpContext = new DefaultHttpContext();
        var strategies = new List<ITenantResolutionStrategy> { strat1, strat2 };

        try
        {
            await middleware.InvokeAsync(httpContext, strategies, store, accessor);
        }
        catch (TenantResolutionConflictException ex)
        {
            Console.WriteLine($"Blocked {ex.FirstStrategy} ({ex.FirstTenantId}) vs {ex.SecondStrategy} ({ex.SecondTenantId})");
        }
    }
}
```

### Explanation
Unlike naive first-match chains, `TenantResolutionMiddleware` evaluates all candidate strategies. If two yield distinct non-empty `TenantId` values, execution stops immediately via `TenantResolutionConflictException` (or writes an HTTP 409 RFC 9457 payload).

### Best Practices
- Enable `options.WriteProblemDetailsOnConflict = true` in production APIs while disabling `IncludeStrategyDetailsInConflictResponse` on external-facing endpoints to limit reconnaissance telemetry.

### Common Pitfalls
- Writing custom short-circuiting resolution loops that return on the first non-null strategy, which reintroduces tenant-override ambiguity bugs.

---

## Recipe 20: Complete Corporate Hierarchy (Tenant + Company + Branch)

### Problem
Enterprise ERPs model 1:N organizational partitioning across Tenant (holding customer), Company (legal entity), and Branch (physical site/warehouse).

### Solution
Implement `IOrganizationContext` and parameterize Dapper commands via `OrganizationDapperExtensions.WithOrganization()`.

### Complete Code
```csharp
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public sealed class CustomOrganizationContext : IOrganizationContext
{
    public ITenantInfo? Tenant { get; init; }
    public bool IsResolved => Tenant is not null && Tenant.IsActive;
    public ITenantInfo RequiredTenant => Tenant ?? throw new TenantNotFoundException("No tenant resolved.");
    public TenantResolutionSource Source => TenantResolutionSource.ExplicitScope;

    public Guid? CompanyId { get; init; }
    public bool HasCompanyContext => CompanyId.HasValue && CompanyId.Value != Guid.Empty;
    public Guid? BranchId { get; init; }
    public IReadOnlyList<Guid> AllowedBranchIds { get; init; } = Array.Empty<Guid>();
    public bool AllBranchesAllowed => false;
}

public static class MultiLevelOrderRepository
{
    public static async Task<IEnumerable<dynamic>> GetOrdersAsync(
        DbConnection connection,
        IOrganizationContext orgContext,
        CancellationToken ct)
    {
        var parameters = new DynamicParameters();
        parameters.WithOrganization(orgContext);

        const string sql = "SELECT * FROM orders WHERE tenant_id = @TenantId AND company_id = @CompanyId AND branch_id = @BranchId";
        return await connection.QueryAsync(new CommandDefinition(sql, parameters, cancellationToken: ct));
    }
}
```

### Explanation
`WithOrganization()` populates `@TenantId`, `@CompanyId`, and `@BranchId` (throwing `InvalidOperationException` if required holding dimensions are missing) and pairs directly with `PostgreSqlOrganizationRlsExtensions.SetOrganizationRlsContextAsync()` for database-tier RLS.

### Best Practices
- Pair `IOrganizationContext` with `IBranchScopeValidator` in ASP.NET Core / SignalR endpoints so users pinning a `X-Branch-ID` header are authorized before touching PostgreSQL RLS.

### Common Pitfalls
- Checking `CompanyId` manually in SQL `CASE` expressions without validating `HasCompanyContext`, which opens accidental full-holding visibility if `CompanyId` is `null`.

---

## Recipe 21: 5-Plane Execution Context Isolation & Endpoint Guarding

### Problem
A platform serves global Control-plane operators, Tenant ERP users, M2M webhook/API integrations, and internal Bootstrap jobs from a single deployable, and must forbid cross-plane contamination.

### Solution
Register `AddMultiPlaneExecutionContext()` and `AddMultiPlaneAspNetCore()`, activate `UseMultiPlaneContext()`, protect endpoints with `.RequireExecutionPlane(...)`, and validate invariants via `MultiPlaneContextValidator`.

### Complete Code
```csharp
using System;
using EricksonLopez.MultiTenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();
builder.Services.AddMultiPlaneExecutionContext();
builder.Services.AddMultiPlaneAspNetCore(options =>
{
    options.RequireCompanyInTenantPlane = true;
    options.RejectInvalidPlaneOnAuthenticatedRequests = true;
    options.RejectMismatchedPinnedBranchHeader = true;
});

var app = builder.Build();
app.UseAuthentication();
app.UseMultiTenancy();
app.UseMultiPlaneContext();

app.MapGet("/control/tenants", (IMultiPlaneContext ctx) =>
{
    var validation = MultiPlaneContextValidator.ValidateRequiredPlane(ctx, ExecutionPlane.Control);
    return validation.IsSuccess ? Results.Ok(new { Plane = ctx.Plane.ToWireCode() }) : Results.Forbid();
}).RequireExecutionPlane(ExecutionPlane.Control);

app.MapGet("/tenant/ledger", (IMultiPlaneContext ctx) =>
{
    return Results.Ok(new { ctx.TenantId, ctx.CompanyId });
}).RequireExecutionPlane(ExecutionPlane.Tenant, ExecutionPlane.M2M);
```

### Explanation
`MultiPlaneContextMiddleware` strips untrusted headers listed in `UntrustedHeadersToStrip`, resolves `Plane`, `TenantId`, `CompanyId`, `BranchId`, `UserId`, and `ServicePrincipalId` strictly from authenticated claims (with optional validated pinned branch header), and binds `IMultiPlaneContextAccessor.Current` via a lexical frame. `.RequireExecutionPlane(...)` applies `RequireExecutionPlaneFilter` to block mismatched callers before handler entry.

### Best Practices
- Keep `RejectInvalidPlaneOnAuthenticatedRequests = true` and `RejectMismatchedPinnedBranchHeader = true` enabled in production, and register a database-backed `IBranchScopeValidator` when branches can be revoked mid-session.

### Common Pitfalls
- Allowing `Control` plane handlers to carry a non-empty `TenantId` or `CompanyId`: `MultiPlaneContextValidator.Validate` treats tenant-contaminated Control contexts as `MultiPlaneErrors.ControlPlaneContaminated` and rejects them fail-closed.

---

## Recipe 22: 1:N Holding Batch Jobs with `MultiTenantJobExecutor`

### Problem
Nightly billing or fiscal reconciliation jobs must enumerate every active `(TenantId, CompanyId)` pair across all tenants without leaking one company's `ITenantContext`, `IMultiPlaneContext`, or EF/Dapper scope into the next company.

### Solution
Implement `ITenantCompanyDiscoveryService`, register `AddMultiTenantJobExecutor<TDiscovery>()`, and run workloads through `IMultiTenantJobExecutor.ForEachActiveCompanyAsync()`.

### Complete Code
```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Jobs;
using Microsoft.Extensions.DependencyInjection;

public sealed class StaticCompanyDiscoveryService : ITenantCompanyDiscoveryService
{
    public Task<IReadOnlyList<TenantCompanyScope>> GetActiveCompaniesAsync(CancellationToken cancellationToken = default)
    {
        var scopes = new List<TenantCompanyScope>
        {
            new(TenantId.Create("11111111-1111-1111-1111-111111111111"), Guid.NewGuid()),
            new(TenantId.Create("22222222-2222-2222-2222-222222222222"), Guid.NewGuid())
        };
        return Task.FromResult<IReadOnlyList<TenantCompanyScope>>(scopes);
    }
}

public static class HoldingBillingRunner
{
    public static async Task<int> RunBillingAsync(IMultiTenantJobExecutor executor, CancellationToken ct)
    {
        return await executor.ForEachActiveCompanyAsync(
            "NightlyBilling",
            async (scopeKey, sp, token) =>
            {
                var ctx = sp.GetRequiredService<IMultiPlaneContext>();
                _ = ctx.CompanyId; // Bound strictly to scopeKey.CompanyId inside fresh DI scope
                await Task.CompletedTask;
            },
            ct);
    }
}
```

### Explanation
`MultiTenantJobExecutor` wraps discovery itself inside `ExecuteInControlPlaneAsync`, then opens a dedicated `AsyncServiceScope` and `MultiPlaneExecutionContext.ForHoldingCompany(tenantId, companyId, isBackgroundExecution: true)` lexical scope for every `TenantCompanyScope`.

### Best Practices
- Supply an `onCompanyFailure` callback if partial batch resilience is required (reporting individual company exceptions without halting healthy companies in the holding group).

### Common Pitfalls
- Looping `foreach (var company in companies)` inside a single DI scope and mutating `TenantId`/`CompanyId` properties — scoped singletons/caches retain the first company's state across iterations.

---

## Recipe 23: Fail-Closed Distributed Cache Partitioning (`IDistributedCache`)

### Problem
Sharing a single Redis or SQL `IDistributedCache` across tenants without mandatory key prefixing allows a developer calling `_cache.GetAsync("invoice-summary")` to accidentally read or overwrite another tenant's cached data.

### Solution
Call `services.AddTenantDistributedCache()` from `EricksonLopez.MultiTenancy.Caching` to decorate `IDistributedCache` with `TenantDistributedCacheDecorator`.

### Complete Code
```csharp
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;

public static class DistributedCacheUsage
{
    public static IServiceCollection ConfigureCache(IServiceCollection services)
    {
        services.AddMultiTenancy();
        services.AddDistributedMemoryCache();
        services.AddTenantDistributedCache(); // Registers Scoped TenantDistributedCacheDecorator
        return services;
    }

    public static async Task RoundtripAsync(IDistributedCache cache, CancellationToken ct)
    {
        var options = new DistributedCacheEntryOptions();
        // Automatically prefixed on the wire as "t:{tenantId:N}:daily-summary"
        await cache.SetAsync("daily-summary", Encoding.UTF8.GetBytes("ok"), options, ct);
        byte[]? cached = await cache.GetAsync("daily-summary", ct);
        _ = cached;
    }
}
```

### Explanation
`TenantDistributedCacheDecorator` inspects `ITenantContextAccessor.TenantContext` on every `Get`/`Set`/`Refresh`/`Remove` call and formats keys deterministically as `t:{tenantId:N}:{key}`. If no valid active tenant is resolved, it throws `TenantNotFoundException` fail-closed rather than writing unpartitioned keys.

### Best Practices
- Always register `AddDistributedMemoryCache()` or `AddStackExchangeRedisCache(...)` **before** `AddTenantDistributedCache()`, and keep `IDistributedCache` consumers in `Scoped` (not `Singleton`) services (`ELMT002`).

### Common Pitfalls
- Calling `AddStackExchangeRedisCache` *after* `AddTenantDistributedCache()`, which overwrites the decorator registration and silently disables tenant key prefixing.

---

## Recipe 24: Pipelined PostgreSQL Read-Only RLS Queries & Role Verification

### Problem
High-throughput SaaS read endpoints run two roundtrips (`BEGIN` + `set_config`, then `SELECT`) per request under PgBouncer transaction pooling, and deployments risk accidentally running with a PostgreSQL superuser or `BYPASSRLS` role.

### Solution
Use `PostgreSqlReadOnlyRlsBatchExtensions` (`QueryMultiPlaneReadOnlyAsync`, `QueryPageMultiPlaneReadOnlyAsync`) for pipelined read-only transactions and call `PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync()` at startup.

### Complete Code
```csharp
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.PostgreSql;

public static class HighThroughputReadService
{
    public static async Task VerifyStartupRoleAsync(DbConnection connection, CancellationToken ct)
    {
        // Rejects postgres/superuser/BYPASSRLS roles and validates RequiredRoleMembership
        _ = await PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync(
            connection,
            new PostgreSqlRolePrivilegeOptions { RequiredRoleMembership = "app_runtime" },
            ct);

        // Fails if any table in non-excluded schemas lacks FORCE ROW LEVEL SECURITY
        await PostgreSqlRlsDiagnostics.EnsureStrictRlsCatalogAsync(
            connection,
            new PostgreSqlRlsCatalogAuditOptions { RequireForceRls = true, RequireRestrictivePolicy = true },
            ct);
    }

    public static async Task<MultiPlaneReadOnlyPageResult<string>> GetPagedInvoicesAsync(
        DbConnection connection,
        IMultiPlaneContext planeContext,
        CancellationToken ct)
    {
        return await connection.QueryPageMultiPlaneReadOnlyAsync<string>(
            planeContext,
            countSql: "SELECT count(*) FROM invoices WHERE status = @Status",
            itemsSql: "SELECT number FROM invoices WHERE status = @Status ORDER BY created_at DESC LIMIT 25",
            parameters: new { Status = "Issued" },
            cancellationToken: ct);
    }
}
```

### Explanation
`QueryPageMultiPlaneReadOnlyAsync` combines the read-only RLS transaction preamble (`BEGIN ISOLATION LEVEL ... READ ONLY; SELECT set_config(...)`), the count query, the items query, and `COMMIT` efficiently while discarding the RLS prologue result set automatically. `PostgreSqlRolePrivilegeVerifier` and `PostgreSqlRlsDiagnostics` enforce database-tier least privilege before serving traffic.

### Best Practices
- Pair `VerifyConnectionString` + `EnsureLeastPrivilegeRoleAsync` + `EnsureStrictRlsCatalogAsync` inside application startup readiness hooks (`IHostedService`) in every production deployment.

### Common Pitfalls
- Using `PostgreSqlReadOnlyRlsBatchExtensions` for `INSERT`/`UPDATE`/`DELETE` mutations — read-only pipelined batches intentionally execute inside `READ ONLY` transactions and must fail on writes (`ApplyMultiPlaneWriteRlsAsync` / `BeginMultiPlaneWriteTransactionAsync` handle write paths).
