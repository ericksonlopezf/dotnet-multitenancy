# Official Public API Reference — EricksonLopez.MultiTenancy

> **Version**: `3.0.0`  
> **Target Frameworks**: `.NET 10.0 LTS` (`net10.0`; `netstandard2.0` for `EricksonLopez.MultiTenancy.Analyzers`)  
> **Documentation Format**: Microsoft Learn Normative 12-Section Reference  
> **Source of Truth**: Compiled assemblies & `PublicAPI.*.txt` across all 16 `src/` packages  
> **Authoritative Inventory**: [docs/showcase/api-inventory.md](showcase/api-inventory.md)

---

## Table of Contents

1. [`EricksonLopez.MultiTenancy.TenantId.Create` / `From` / `TryCreate`](#ericksonlopezmultitenancytenantidcreate--from--trycreate)
2. [`EricksonLopez.MultiTenancy.ITenantContext.RequiredTenant`](#ericksonlopezmultitenancyitenantcontextrequiredtenant)
3. [`EricksonLopez.MultiTenancy.ITenantScopeFactory.CreateScope`](#ericksonlopezmultitenancyitenantscopefactorycreatescope)
4. [`EricksonLopez.MultiTenancy.MultiPlaneContextValidator.Validate`](#ericksonlopezmultitenancymultiplanecontextvalidatorvalidate)
5. [`EricksonLopez.MultiTenancy.MultiPlaneExecutionContext.ForHoldingCompany`](#ericksonlopezmultitenancymultiplaneexecutioncontextforholdingcompany)
6. [`EricksonLopez.MultiTenancy.AmbientMultiPlaneContextAccessor.BeginScope`](#ericksonlopezmultitenancyambientmultiplanecontextaccessorbeginscope)
7. [`EricksonLopez.MultiTenancy.Jobs.MultiTenantJobExecutor.ForEachActiveCompanyAsync`](#ericksonlopezmultitenancyjobsmultitenantjobexecutorforeachactivecompanyasync)
8. [`EricksonLopez.MultiTenancy.Stores.CachedTenantStore<TTenant>.GetTenantAsync`](#ericksonlopezmultitenancystorescachedtenantstorettenantgettenantasync)
9. [`EricksonLopez.MultiTenancy.Stores.HttpRemoteTenantStore<TTenant>.GetTenantAsync`](#ericksonlopezmultitenancystoreshttpremotetenantstorettenantgettenantasync)
10. [`EricksonLopez.MultiTenancy.AspNetCore.TenantResolutionMiddleware.InvokeAsync`](#ericksonlopezmultitenancyaspnetcoretenantresolutionmiddlewareinvokeasync)
11. [`EricksonLopez.MultiTenancy.AspNetCore.MultiPlaneContextMiddleware.InvokeAsync`](#ericksonlopezmultitenancyaspnetcoremultiplanecontextmiddlewareinvokeasync)
12. [`EricksonLopez.MultiTenancy.AspNetCore.SignalRTenantIsolation.ValidateHubCallerScopeAsync`](#ericksonlopezmultitenancyaspnetcoresignalrtenantisolationvalidatehubcallerscopeasync)
13. [`EricksonLopez.MultiTenancy.Authentication.TenantAuthenticationExtensions.AddPerTenantAuthentication<TTenant>`](#ericksonlopezmultitenancyauthenticationtenantauthenticationextensionsaddpertenantauthenticationttenant)
14. [`EricksonLopez.MultiTenancy.Caching.TenantDistributedCacheDecorator.SetAsync`](#ericksonlopezmultitenancycachingtenantdistributedcachedecoratorsetasync)
15. [`EricksonLopez.MultiTenancy.Configuration.ConfigurationMultiTenancyBuilderExtensions.AddConfigurationTenantStore<TTenant>`](#ericksonlopezmultitenancyconfigurationconfigurationmultitenancybuilderextensionsaddconfigurationtenantstorettenant)
16. [`EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions.CreateTenantParameters`](#ericksonlopezmultitenancydappertenantdapperextensionscreatetenantparameters)
17. [`EricksonLopez.MultiTenancy.Dapper.MultiPlaneDapperExtensions.CreateMultiPlaneParameters`](#ericksonlopezmultitenancydappermultiplanedapperextensionscreatemultiplaneparameters)
18. [`EricksonLopez.MultiTenancy.PostgreSql.PostgreSqlRlsExtensions.BeginTenantTransactionAsync`](#ericksonlopezmultitenancypostgresqlpostgresqlrlsextensionsbegintenanttransactionasync)
19. [`EricksonLopez.MultiTenancy.PostgreSql.PostgreSqlReadOnlyRlsBatchExtensions.QueryPageMultiPlaneReadOnlyAsync<T>`](#ericksonlopezmultitenancypostgresqlpostgresqlreadonlyrlsbatchextensionsquerypagemultiplanereadonlyasynct)
20. [`EricksonLopez.MultiTenancy.PostgreSql.PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync`](#ericksonlopezmultitenancypostgresqlpostgresqlroleprivilegeverifierensureleastprivilegeroleasync)
21. [`EricksonLopez.MultiTenancy.SqlServer.SqlServerSessionContextExtensions.BeginTenantTransactionAsync`](#ericksonlopezmultitenancysqlserversqlserversessioncontextextensionsbegintenanttransactionasync)
22. [`EricksonLopez.MultiTenancy.MySql.MySqlTenantExtensions.BeginTenantTransactionAsync` & `MariaDbTenantExtensions`](#ericksonlopezmultitenancymysqlmysqltenantextensionsbegintenanttransactionasync--mariadbtenantextensions)
23. [`EricksonLopez.MultiTenancy.Oracle.OracleVpdExtensions.BeginTenantTransactionAsync`](#ericksonlopezmultitenancyoracleoraclevpdextensionsbegintenanttransactionasync)
24. [`EricksonLopez.MultiTenancy.Sqlite.SqliteTenantConnectionFactory.CreateConnection`](#ericksonlopezmultitenancysqlitesqlitetenantconnectionfactorycreateconnection)
25. [`EricksonLopez.MultiTenancy.OpenTelemetry.TenantActivityExtensions.EnrichWithTenant`](#ericksonlopezmultitenancyopentelemetrytenantactivityextensionsenrichwithtenant)
26. [`EricksonLopez.MultiTenancy.Testing.MultiPlaneContextBuilder.Build`](#ericksonlopezmultitenancytestingmultiplanecontextbuilderbuild)
27. [`EricksonLopez.MultiTenancy.Analyzers` (`ELMT001`–`ELMT004`)](#ericksonlopezmultitenancyanalyzers-elmt001elmt004)

---

## `EricksonLopez.MultiTenancy.TenantId.Create` / `From` / `TryCreate`

### 1. Signature
```csharp
public static TenantId NewId();
public static TenantId Create(Guid value);
public static TenantId Create(string value);
public static TenantId Create(ReadOnlySpan<char> value);
public static Result<TenantId> From(Guid value);
public static Result<TenantId> From(string? value);
public static Result<TenantId> From(ReadOnlySpan<char> value);
public static bool TryCreate(Guid value, out TenantId tenantId);
public static bool TryCreate(string? value, out TenantId tenantId);
public static bool TryCreate(ReadOnlySpan<char> value, out TenantId tenantId);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `value` | `Guid` / `string?` / `ReadOnlySpan<char>` | Input GUID value or 32/36-char representation; `Guid.Empty`, `null`, or malformed text fails validation. | Must satisfy contract type and state invariants | None (required) |
| `tenantId` | `out TenantId` | Receives the parsed non-empty `TenantId`, or `TenantId.Empty` when `TryCreate` returns `false`. | Receives the parsed non-empty `TenantId`, or `TenantId.Empty` when `TryCreate` returns `false` | None (required) |

### 3. Returns
`TenantId` (`NewId`, `Create`), `Result<TenantId>` (`From`), or `bool` (`TryCreate`) backed by an immutable 16-byte `readonly record struct` implementing `IEquatable<TenantId>`, `IComparable<TenantId>`, `ISpanParsable<TenantId>`, and `IUtf8SpanFormattable`.

### 4. Exceptions & Failure Contracts
- `Create(...)`: Guard exception (`ArgumentException` or `FormatException`) when `value` is `Guid.Empty` or unparseable.
- `From(...)`: Returns `Result.Failure<TenantId>(TenantErrors.InvalidId(...))` without throwing exceptions.
- `TryCreate(...)`: Never throws; returns `false` on invalid or empty input.

### 5. Remarks
`TenantId` is decorated with `[JsonConverter(typeof(TenantIdJsonConverter))]` and `[TypeConverter(typeof(TenantIdTypeConverter))]`, supporting zero-reflection Native AOT serialization for both scalar values and `Dictionary<TenantId, TValue>` property keys (`ReadAsPropertyName`/`WriteAsPropertyName`). `NewId()` emits UUIDv7 (`Guid.CreateVersion7()`) for monotonic PostgreSQL/SQL Server index locality.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.MultiTenancy;

var id = TenantId.Create("11111111-1111-1111-1111-111111111111");
if (TenantId.TryCreate("22222222-2222-2222-2222-222222222222".AsSpan(), out var spanId))
{
    Console.WriteLine($"Comparable: {id < spanId}");
}
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.MultiTenancy;
using EricksonLopez.Result;

Result<TenantId> parsed = TenantId.From("not-a-guid".AsSpan());
Error? failure = parsed.IsFailure ? parsed.Error : null; // Tenant.InvalidId
```

### 8. Best Practices
- Use `TenantId` for every tenant primary/foreign key and repository contract across Domain and Application layers.
- Prefer `From(ReadOnlySpan<char>)` or `TryCreate(ReadOnlySpan<char>, out ...)` inside middleware/header parsers.

### 9. Performance Profile
`O(1)` time complexity; `0 B` heap allocation on `Guid`, `ReadOnlySpan<char>`, equality, and `TryFormat` UTF-8/UTF-16 hot paths.

### 10. Common Errors
- Passing `Guid.Empty` to `TenantId.Create(Guid.Empty)`, triggering `ArgumentException`; use `TenantId.Empty` only as an explicit unresolved sentinel.

### 11. When to Use
Any domain entity, DTO, cache key, or database parameter representing a tenant boundary.

### 12. When NOT to Use
Do not represent `CompanyId` or `BranchId` as `TenantId` — use `Guid` / `ICompanyContext` / `IBranchContext` to avoid cross-dimension type confusion.

---

## `EricksonLopez.MultiTenancy.ITenantContext.RequiredTenant`

### 1. Signature
```csharp
public interface ITenantContext
{
    ITenantInfo? Tenant { get; }
    [MemberNotNullWhen(true, nameof(Tenant))]
    bool IsResolved { get; }
    TenantResolutionSource Source { get; }
    ITenantInfo RequiredTenant { get; }
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `None` | `—` | Read-only scoped property on `ITenantContext`. | Parameterless entry / type-level contract | N/A |

### 3. Returns
`ITenantInfo` guaranteed non-null, non-empty `Id`, and `IsActive == true`.

### 4. Exceptions & Failure Contracts
- Throws `TenantNotFoundException` if `Tenant` is `null` or `Tenant.Id.IsEmpty`.
- Throws `TenantInactiveException` if `Tenant.IsActive` is `false`.

### 5. Remarks
`ITenantContext` is registered as `ServiceLifetime.Scoped` via `AddMultiTenancy()`, backed by `ScopedTenantContextAccessor` (write-once per DI scope). `[MemberNotNullWhen(true, nameof(Tenant))]` on `IsResolved` satisfies nullable static analysis in optional-tenant handlers.

### 6. Basic Example
```csharp
using EricksonLopez.MultiTenancy;

public static string GetCurrentTenantSlug(ITenantContext context)
    => context.RequiredTenant.Name;
```

### 7. Advanced Example
```csharp
using EricksonLopez.MultiTenancy;

public static string ResolveLabelOrPlatform(ITenantContext context)
    => context.IsResolved ? context.Tenant.Name : "anonymous-platform";
```

### 8. Best Practices
- Protect Minimal API endpoints with `.RequireTenant()` so invalid/inactive tenants are rejected as HTTP 401/403 before accessing `RequiredTenant`.

### 9. Performance Profile
`O(1)` property read; `0 B` allocation when active.

### 10. Common Errors
- Reading `RequiredTenant` inside a `Singleton` service or `.AllowAnonymousTenant()` endpoint (triggers `ELMT002` at compile time or `TenantNotFoundException` at runtime).

### 11. When to Use
Inside tenant-scoped application handlers, Dapper repositories, and protected endpoints.

### 12. When NOT to Use
Inside Control-plane / Platform-Admin services where no tenant is expected — inject `IMultiPlaneContext` or `IPlatformAdminContext` instead.

---

## `EricksonLopez.MultiTenancy.ITenantScopeFactory.CreateScope`

### 1. Signature
```csharp
ITenantScope CreateScope(
    ITenantInfo tenant,
    TenantResolutionSource source = TenantResolutionSource.ExplicitScope);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `tenant` | `ITenantInfo` | Non-null active tenant metadata bound to the new scope. | Non-null active tenant metadata bound to the new scope | None (required) |
| `source` | `TenantResolutionSource` | Audit origin recorded on `ITenantContext.Source` (commonly `BackgroundJob` or `MessageMetadata`). | Must satisfy contract type and state invariants | `TenantResolutionSource.ExplicitScope` |

### 3. Returns
`ITenantScope` (`IDisposable` and `IAsyncDisposable`) exposing an isolated `IServiceProvider` and pre-bound `ITenantContext`.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentNullException` if `tenant` is `null`.
- Throws `ArgumentException` if `tenant.Id.IsEmpty`, and `TenantInactiveException` if `!tenant.IsActive`.

### 5. Remarks
`DefaultTenantScopeFactory` allocates a fresh `AsyncServiceScope`, binds its scoped `ITenantContextAccessor`, and pushes a parent-linked `AmbientTenantContextHolder` lexical node so async continuations restore cleanly on `DisposeAsync()`. Registered as `Singleton`.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public static async Task RunScopedAsync(ITenantScopeFactory factory, ITenantInfo tenant, CancellationToken ct)
{
    await using var scope = factory.CreateScope(tenant, TenantResolutionSource.BackgroundJob);
    var context = scope.ServiceProvider.GetRequiredService<ITenantContext>();
    _ = context.RequiredTenant.Id;
    await Task.CompletedTask;
}
```

### 7. Advanced Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;

public static async Task FanOutAsync(ITenantStore store, ITenantScopeFactory factory, CancellationToken ct)
{
    await foreach (var tenant in store.GetAllStreamAsync(ct))
    {
        if (!tenant.IsActive) continue;
        await using var scope = factory.CreateScope(tenant, TenantResolutionSource.BackgroundJob);
        _ = scope.TenantContext.RequiredTenant;
    }
}
```

### 8. Best Practices
- Always dispose via `await using` so `IAsyncDisposable` services (e.g., `NpgsqlConnection`, `DbTransaction`) tear down asynchronously without deadlocks.

### 9. Performance Profile
Allocates one DI `AsyncServiceScope` and one lexical `ScopeNode` per tenant iteration; `O(1)` disposal.

### 10. Common Errors
- Processing multiple tenants inside one shared DI scope without calling `CreateScope` per tenant, causing cached scoped services to reuse Tenant A's state for Tenant B.

### 11. When to Use
Message consumers, Hangfire/Quartz jobs, `BackgroundService` workers, and multi-tenant fan-out loops.

### 12. When NOT to Use
Inside 1:N Holding jobs across companies under the same tenant — prefer `IMultiTenantJobExecutor.ForEachActiveCompanyAsync`.

---

## `EricksonLopez.MultiTenancy.MultiPlaneContextValidator.Validate`

### 1. Signature
```csharp
public static Result Validate(IMultiPlaneContext context, MultiPlaneValidationOptions? options = null);
public static Result ValidateRequiredPlane(IMultiPlaneContext context, ExecutionPlane expectedPlane, MultiPlaneValidationOptions? options = null);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `context` | `IMultiPlaneContext` | Non-null current 5-Plane context. | Non-null current 5-Plane context | None (required) |
| `expectedPlane` | `ExecutionPlane` | Exact required plane (`Control`, `Tenant`, `M2M`, or `Bootstrap`) for `ValidateRequiredPlane`. | Exact required plane (`Control`, `Tenant`, `M2M`, or `Bootstrap`) for `ValidateRequiredPlane` | None (required) |
| `options` | `MultiPlaneValidationOptions?` | Optional strictness flags (`RequireCompanyInTenantPlane`, `RequireCompanyInM2MPlane`, `RequireBackgroundForBootstrapPlane`). | Optional; may be `null` | `null` |

### 3. Returns
`EricksonLopez.Result.Result` indicating validity or describing the invariant violation using `MultiPlaneErrors`.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentNullException` if `context` is `null`.
- Expected validation violations never throw: returns `Result.Failure(MultiPlaneErrors.*)` (`UnspecifiedPlane`, `ControlPlaneContaminated`, `TenantContextMissing`, `CompanyContextMissing`, `OrphanBranchContext`, `M2MHumanUserProhibited`, `BootstrapNetworkProhibited`, `PlaneForbidden`, etc.).

### 5. Remarks
Stateless, thread-safe, Native AOT-safe static validator checking structural isolation across all 5 planes before any database command or mutation executes.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.MultiTenancy;

var ctx = MultiPlaneExecutionContext.ForHoldingCompany(TenantId.NewId(), Guid.NewGuid());
var result = MultiPlaneContextValidator.ValidateRequiredPlane(ctx, ExecutionPlane.Tenant);
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.MultiTenancy;

var contaminated = new MultiPlaneExecutionContext(ExecutionPlane.Control, TenantId.NewId());
var validation = MultiPlaneContextValidator.Validate(contaminated);
// validation.IsFailure == true; validation.Error == MultiPlaneErrors.ControlPlaneContaminated
```

### 8. Best Practices
- Call `ValidateRequiredPlane` at application-service boundaries even when endpoints already carry `.RequireExecutionPlane(...)` (Defense-in-Depth for internal callers).

### 9. Performance Profile
`O(1)` branch checks; `0 B` allocation on `Result.Success()`.

### 10. Common Errors
- Populating `UserId` alongside `ExecutionPlane.M2M` or setting `BranchId` without `CompanyId`, triggering `M2MHumanUserProhibited` / `OrphanBranchContext`.

### 11. When to Use
Every boundary handling mixed `Control`, `Tenant`, `M2M`, and `Bootstrap` workflows.

### 12. When NOT to Use
Single-plane tenant-only APIs that do not opt into `IMultiPlaneContext` — use `ITenantContext.RequiredTenant` directly.

---

## `EricksonLopez.MultiTenancy.MultiPlaneExecutionContext.ForHoldingCompany`

### 1. Signature
```csharp
public static MultiPlaneExecutionContext ForControlPlane(Guid? operatorUserId = null, string? correlationId = null, bool isAuthenticated = true, bool isBackgroundExecution = false);
public static MultiPlaneExecutionContext ForTenant(TenantId tenantId, Guid? companyId = null, Guid? userId = null, Guid? branchId = null, string? correlationId = null, bool isAuthenticated = true, bool isBackgroundExecution = false);
public static MultiPlaneExecutionContext ForHoldingCompany(TenantId tenantId, Guid companyId, Guid? userId = null, Guid? branchId = null, string? correlationId = null, bool isAuthenticated = true, bool isBackgroundExecution = false);
public static MultiPlaneExecutionContext ForM2M(TenantId tenantId, Guid servicePrincipalId, Guid? companyId = null, Guid? branchId = null, string? correlationId = null, bool isAuthenticated = true, bool isBackgroundExecution = false);
public static MultiPlaneExecutionContext ForBootstrap(string? correlationId = null);
public static MultiPlaneExecutionContext Unauthenticated(string? correlationId = null);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `tenantId` | `TenantId` | Non-empty `TenantId` for `Tenant`, `HoldingCompany`, and `M2M` factories. | Non-empty `TenantId` for `Tenant`, `HoldingCompany`, and `M2M` factories | None (required) |
| `companyId` | `Guid` / `Guid?` | Legal entity identifier; mandatory non-empty in `ForHoldingCompany`. | Legal entity identifier; mandatory non-empty in `ForHoldingCompany` | `null` |
| `servicePrincipalId` | `Guid` | Non-empty service principal ID required by `ForM2M`. | Non-empty service principal ID required by `ForM2M` | None (required) |
| `branchId` / `userId` / `correlationId` | `Guid?` / `string?` | Optional organizational unit, user identity, and trace correlation ID. | Optional; may be `null` | `null` |

### 3. Returns
Immutable `MultiPlaneExecutionContext` instance implementing `IMultiPlaneContext` and `ICompanyContext`.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentException` if `tenantId.IsEmpty` or required `companyId == Guid.Empty` / `servicePrincipalId == Guid.Empty`.

### 5. Remarks
Prefer factory methods over the public constructor so plane invariants (such as forbidding tenant/company IDs on Control/Bootstrap planes) are enforced at construction time.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.MultiTenancy;

var ctx = MultiPlaneExecutionContext.ForHoldingCompany(
    tenantId: TenantId.NewId(),
    companyId: Guid.NewGuid());
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.MultiTenancy;

var m2m = MultiPlaneExecutionContext.ForM2M(
    tenantId: TenantId.NewId(),
    servicePrincipalId: Guid.NewGuid(),
    companyId: Guid.NewGuid(),
    correlationId: "trace-webhook-01");
```

### 8. Best Practices
- Use `ForBootstrap()` strictly for background database seeding/migrations (`IsBackgroundExecution == true`), never for HTTP endpoints.

### 9. Performance Profile
Single small heap allocation (`sealed class`); zero reflection.

### 10. Common Errors
- Passing `Guid.Empty` for `companyId` into `ForHoldingCompany`, which fails construction immediately.

### 11. When to Use
Producing explicit `IMultiPlaneContext` scopes in middleware, job executors, and unit/integration harnesses.

### 12. When NOT to Use
Never store a returned instance in a `static` field (`ELMT001`).

---

## `EricksonLopez.MultiTenancy.AmbientMultiPlaneContextAccessor.BeginScope`

### 1. Signature
```csharp
public AmbientMultiPlaneContextAccessor(Func<IMultiPlaneContext>? fallbackResolver = null);
public IMultiPlaneContext Current { get; }
public IDisposable BeginScope(IMultiPlaneContext context);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `context` | `IMultiPlaneContext` | Non-null plane context activated for the lexical scope lifetime. | Non-null plane context activated for the lexical scope lifetime | None (required) |

### 3. Returns
An `IDisposable` lexical scope frame (`ScopeNode`) that restores the exact parent frame on disposal.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentNullException` if `context` is `null`.

### 5. Remarks
Thread-safe across `async`/`await` continuations via `AsyncLocal<ScopeNode?>`. Supports safe out-of-order disposal by marking frames disposed and pruning toward the nearest live ancestor (`REJECT-007`).

### 6. Basic Example
```csharp
using EricksonLopez.MultiTenancy;

var accessor = new AmbientMultiPlaneContextAccessor();
using (accessor.BeginScope(MultiPlaneExecutionContext.ForControlPlane()))
{
    _ = accessor.Current.Plane; // ExecutionPlane.Control
}
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.MultiTenancy;

var accessor = new AmbientMultiPlaneContextAccessor();
using var control = accessor.BeginScope(MultiPlaneExecutionContext.ForControlPlane());
using (accessor.BeginScope(MultiPlaneExecutionContext.ForHoldingCompany(TenantId.NewId(), Guid.NewGuid())))
{
    _ = accessor.Current.Plane; // ExecutionPlane.Tenant
}
// Deterministically restored to ExecutionPlane.Control here
```

### 8. Best Practices
- Register via `services.AddMultiPlaneExecutionContext()` and always consume scopes inside `using` blocks.

### 9. Performance Profile
`O(1)` stack push; pruned `O(k)` on out-of-order dispose where `k` is disposed depth (`k=1` in LIFO).

### 10. Common Errors
- Neglecting to wrap `BeginScope` in `using`, keeping the child frame pinned in the async call context.

### 11. When to Use
Middleware, `MultiTenantJobExecutor`, and explicit cross-plane worker transitions.

### 12. When NOT to Use
Do not use raw `AsyncLocal` mutations directly in application handlers (`REJECT-007`).

---

## `EricksonLopez.MultiTenancy.Jobs.MultiTenantJobExecutor.ForEachActiveCompanyAsync`

### 1. Signature
```csharp
public Task<int> ForEachActiveCompanyAsync(
    string jobName,
    Func<TenantCompanyScope, IServiceProvider, CancellationToken, Task> action,
    CancellationToken cancellationToken = default);

public Task ExecuteInControlPlaneAsync(
    string jobName,
    Func<IServiceProvider, CancellationToken, Task> action,
    CancellationToken cancellationToken = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `jobName` | `string` | Non-whitespace diagnostic job identifier. | Non-whitespace diagnostic job identifier | None (required) |
| `action` | `Func<TenantCompanyScope, IServiceProvider, CancellationToken, Task>` | Delegate executed in an isolated DI + holding `IMultiPlaneContext` scope per `(TenantId, CompanyId)`. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token propagated between iterations. | Cooperative cancellation token propagated between iterations | `default` (`CancellationToken.None`) |

### 3. Returns
`Task<int>` count of active `(TenantId, CompanyId)` scopes processed cleanly.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentException` / `ArgumentNullException` on invalid `jobName` or `null` `action`.
- When `onCompanyFailure` is `null` (constructor parameter), non-cancellation exceptions per company are caught and isolated so remaining company scopes continue executing; when `onCompanyFailure` is supplied, individual failures invoke the callback (with callback exceptions isolated) and increment only successful company executions. Caller `OperationCanceledException` propagates.

### 5. Remarks
Registered as `Singleton` via `services.AddMultiTenantJobExecutor<TDiscovery>()`. Wraps `ITenantCompanyDiscoveryService.GetActiveCompaniesAsync` inside `ExecuteInControlPlaneAsync`, then opens a dedicated `IServiceScope` + `ExecutionPlane.Tenant` holding scope per company.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.Jobs;

public static Task<int> DispatchInvoicesAsync(IMultiTenantJobExecutor executor, CancellationToken ct)
    => executor.ForEachActiveCompanyAsync("InvoiceBatch", (scope, sp, token) => Task.CompletedTask, ct);
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.MultiTenancy.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Register custom discovery + failure handler in DI:
// services.AddMultiTenantJobExecutor<MyCompanyDiscovery>();
```

### 8. Best Practices
- Always resolve database connections and repositories from the delegate's `sp` parameter (`IServiceProvider`), never from captured outer scope fields.

### 9. Performance Profile
`1` `AsyncServiceScope` and `1` `ScopeNode` per active company; sequential isolation prevents scoped DbConnection contention.

### 10. Common Errors
- Executing company discovery queries on RLS-enforced tables without `Control` plane handling (`ExecuteInControlPlaneAsync` solves discovery plane scoping automatically).

### 11. When to Use
1:N holding ERP batch jobs (billing, payroll, fiscal sync, notifications).

### 12. When NOT to Use
Single-tenant webhook callbacks — use `ITenantScopeFactory.CreateScope` instead.

---

## `EricksonLopez.MultiTenancy.Stores.CachedTenantStore<TTenant>.GetTenantAsync`

### 1. Signature
```csharp
public Task<Result<TTenant>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default);
public Task<Result<TTenant>> GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken = default);
public void Invalidate(TenantId tenantId);
public void InvalidateByIdentifier(string identifier);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `tenantId` | `TenantId` | Strongly-typed tenant key (`TenantId.Empty` returns failure). | Must satisfy method domain range / non-empty invariants | None (required) |
| `identifier` | `string` | Subdomain/slug lookup key. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |

### 3. Returns
`Task<Result<TTenant>>` from `IMemoryCache` or underlying `ITenantStore<TTenant>`/`ITenantLookupStore<TTenant>`.

### 4. Exceptions & Failure Contracts
- Store misses return `Result.Failure<TTenant>(TenantErrors.NotFound(tenantId))` (or negative-cached miss when `EnableNegativeCaching = true`).

### 5. Remarks
Decorator registered via `services.AddCachedTenantStore<TTenant>()`. `GetAllStreamAsync` intentionally delegates directly to `_innerStore` without caching the entire tenant catalog in memory.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Stores;
using Microsoft.Extensions.DependencyInjection;

public static void RegisterCachedStore(IServiceCollection services)
{
    services.AddMemoryCache();
    services.AddInMemoryTenantStore<TenantInfo>();
    services.AddCachedTenantStore<TenantInfo>(o => o.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10));
}
```

### 7. Advanced Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Stores;

public static async Task EvictAndRefreshAsync(CachedTenantStore<TenantInfo> cachedStore, TenantInfo tenant, CancellationToken ct)
{
    cachedStore.Invalidate(tenant.Id);
    cachedStore.InvalidateByIdentifier(tenant.Name);
    _ = await cachedStore.GetTenantAsync(tenant.Id, ct);
}
```

### 8. Best Practices
- Enable `EnableNegativeCaching = true` with short `NegativeCacheExpirationRelativeToNow` (`<= 60s`) to prevent database store exhaustion from brute-force spoofed `X-Tenant-ID` requests.

### 9. Performance Profile
Sub-microsecond `IMemoryCache` hit after warm-up; bounds memory growth via `EntrySize` when `MemoryCacheOptions.SizeLimit` is enabled.

### 10. Common Errors
- Forgetting `services.AddMemoryCache()` before `AddCachedTenantStore()`, causing DI resolution to fail at startup.

### 11. When to Use
Any deployment backing tenant lookups with PostgreSQL or remote HTTP calls.

### 12. When NOT to Use
When tenant suspensions must propagate in `< 1s` across nodes without cache invalidation events — combine invalidation hooks or shrink `AbsoluteExpirationRelativeToNow`.

---

## `EricksonLopez.MultiTenancy.Stores.HttpRemoteTenantStore<TTenant>.GetTenantAsync`

### 1. Signature
```csharp
public HttpRemoteTenantStore(
    HttpClient httpClient,
    IOptions<HttpRemoteTenantStoreOptions> options,
    JsonTypeInfo<TTenant>? jsonTypeInfo = null);
public Task<Result<TTenant>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default);
public Task<Result<TTenant>> GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `httpClient` | `HttpClient` | Typed client managed via `IHttpClientFactory`. | Must satisfy contract type and state invariants | None (required) |
| `options` | `IOptions<HttpRemoteTenantStoreOptions>` | Endpoint templates (`EndpointTemplate`, `IdentifierEndpointTemplate`), `BaseAddress`, `RequireHttps` (`true` default), `Timeout`. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |
| `jsonTypeInfo` | `JsonTypeInfo<TTenant>?` | Optional source-generated `JsonTypeInfo<TTenant>` eliminating reflection for Native AOT. | Optional; may be `null` | `null` |

### 3. Returns
`Task<Result<TTenant>>` deserialized from the control-plane JSON endpoint.

### 4. Exceptions & Failure Contracts
- Rejects insecure `http://` schemes when `RequireHttps = true` (throws `ArgumentException` on constructor `BaseAddress` validation; returns `Result.Failure<TTenant>` on runtime endpoint/URL validation or HTTP errors).
- HTTP 404 / transport errors map cleanly to `Result.Failure<TTenant>(...)`.

### 5. Remarks
Register via `services.AddHttpRemoteTenantStore<TenantInfo>(jsonContext.TenantInfo, opts => ...)` to achieve 100% reflection-free AOT compatibility.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public static void RegisterHttpStore(IServiceCollection services)
{
    services.AddHttpRemoteTenantStore<TenantInfo>(options =>
    {
        options.BaseAddress = new Uri("https://tenants.internal/");
        options.RequireHttps = true;
    });
}
```

### 7. Advanced Example
```csharp
using System;
using System.Text.Json.Serialization.Metadata;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public static void RegisterAotHttpStore(IServiceCollection services, JsonTypeInfo<TenantInfo> typeInfo)
{
    services.AddHttpRemoteTenantStore<TenantInfo>(typeInfo, options =>
    {
        options.BaseAddress = new Uri("https://tenants.internal/");
        options.Timeout = TimeSpan.FromSeconds(5);
    });
}
```

### 8. Best Practices
- Always pass a `JsonSerializerContext` `JsonTypeInfo<TTenant>` in Native AOT builds and wrap with `AddCachedTenantStore<TTenant>()`.

### 9. Performance Profile
Network I/O bound (`1` HTTP GET per cache miss); `0` reflection allocations when `JsonTypeInfo<TTenant>` is supplied.

### 10. Common Errors
- Leaving `RequireHttps = true` with an `http://` local URL in tests without explicitly setting `RequireHttps = false` for local loopback harnesses.

### 11. When to Use
Distributed microservices fetching tenant configuration from a centralized Control-Plane catalog service.

### 12. When NOT to Use
Do not use when services share the PostgreSQL catalog database directly — prefer `PostgreSqlTenantStore` + `CachedTenantStore`.

---

## `EricksonLopez.MultiTenancy.AspNetCore.TenantResolutionMiddleware.InvokeAsync`

### 1. Signature
```csharp
public Task InvokeAsync(
    HttpContext context,
    IEnumerable<ITenantResolutionStrategy> strategies,
    ITenantStore tenantStore,
    ITenantContextAccessor accessor);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `context` | `HttpContext` | Current HTTP request context. | Must satisfy contract type and state invariants | None (required) |
| `strategies` | `IEnumerable<ITenantResolutionStrategy>` | All registered `ITenantResolutionStrategy` instances evaluated non-short-circuiting. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |
| `tenantStore` | `ITenantStore` | Tenant metadata catalog verifying existence and `IsActive`. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |
| `accessor` | `ITenantContextAccessor` | Scoped write-once accessor receiving resolved `TenantContext`. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |

### 3. Returns
`Task` completing after downstream middleware execution.

### 4. Exceptions & Failure Contracts
- Throws `TenantResolutionConflictException` (or writes HTTP `409 Conflict` ProblemDetails when `WriteProblemDetailsOnConflict = true`) on conflicting strategy outputs (`ADR-008`).
- Emits HTTP `403` / `404` / `401` or throws per `TenantResolutionMiddlewareOptions` when `FailOnStoreMiss`, `RejectInactiveTenants`, or `RequireTenant` apply.

### 5. Remarks
Evaluates ALL strategies (`ClaimTenantResolutionStrategy`, `InternalGatewayHeaderTenantResolutionStrategy`, `HostNameTenantResolutionStrategy`, `RouteTenantResolutionStrategy`, `BasePathTenantResolutionStrategy`, `HeaderTenantResolutionStrategy`, `StaticTenantResolutionStrategy`, `DelegateTenantResolutionStrategy`) to close silent header-override attacks (`ADR-003`).

### 6. Basic Example
```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using EricksonLopez.MultiTenancy;

var builder = WebApplication.CreateBuilder();
builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();
var app = builder.Build();
app.UseMultiTenancy();
```

### 7. Advanced Example
```csharp
using Microsoft.Extensions.DependencyInjection;
using EricksonLopez.MultiTenancy;

public static void ConfigureConflictProblemDetails(IServiceCollection services)
{
    services.AddAspNetCoreMultiTenancy(options =>
    {
        options.WriteProblemDetailsOnConflict = true;
        options.IncludeStrategyDetailsInConflictResponse = false;
        options.RejectInactiveTenants = true;
        options.FailOnStoreMiss = true;
    });
}
```

### 8. Best Practices
- Call `app.UseAuthentication()` before `app.UseMultiTenancy()`, and set `IncludeStrategyDetailsInConflictResponse = false` in public-facing environments.

### 9. Performance Profile
Evaluates strategies sequentially with `ValueTask<Result<TenantId>>` (`0` Task heap allocations when strategies complete synchronously).

### 10. Common Errors
- Registering both JWT claim tenant extraction and a conflicting test `X-Tenant-ID` header during local testing, which properly fails closed with HTTP 409 / `TenantResolutionConflictException`.

### 11. When to Use
All ASP.NET Core Web APIs and Minimal API services handling multi-tenant HTTP traffic.

### 12. When NOT to Use
SignalR hub method invocations run inside `MultiTenantSignalRHubFilter`; non-HTTP background jobs use `ITenantScopeFactory`.

---

## `EricksonLopez.MultiTenancy.AspNetCore.MultiPlaneContextMiddleware.InvokeAsync`

### 1. Signature
```csharp
public Task InvokeAsync(HttpContext context, IMultiPlaneContextAccessor accessor);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `context` | `HttpContext` | Current HTTP request context after `UseAuthentication()` and `UseMultiTenancy()`. | Must satisfy contract type and state invariants | None (required) |
| `accessor` | `IMultiPlaneContextAccessor` | Ambient lexical frame manager receiving the resolved `IMultiPlaneContext`. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |

### 3. Returns
`Task` wrapping the downstream pipeline inside an `accessor.BeginScope(...)` frame.

### 4. Exceptions & Failure Contracts
- Short-circuits with HTTP `403 Forbidden` (or HTTP `401`) if claims declare an invalid plane while `RejectInvalidPlaneOnAuthenticatedRequests = true`, pinned branch validation (`IBranchScopeValidator`) rejects `X-Branch-ID`, or an active tenant check fails.

### 5. Remarks
Strips untrusted spoofable headers declared in `MultiPlaneAspNetCoreOptions.UntrustedHeadersToStrip` and binds authenticated Control, Tenant, or M2M identities cleanly before endpoints execute `.RequireExecutionPlane(...)`.

### 6. Basic Example
```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

public static void WireMultiPlane(WebApplicationBuilder builder)
{
    builder.Services.AddMultiPlaneExecutionContext();
    builder.Services.AddMultiPlaneAspNetCore();
    var app = builder.Build();
    app.UseMultiTenancy();
    app.UseMultiPlaneContext();
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public static void ConfigureStrictMultiPlane(IServiceCollection services)
{
    services.AddMultiPlaneAspNetCore(options =>
    {
        options.RequireCompanyInTenantPlane = true;
        options.RequireCompanyInM2MPlane = true;
        options.RejectMismatchedPinnedBranchHeader = true;
        options.ValidateTenantActiveInStore = true;
    });
}
```

### 8. Best Practices
- Always register `IBranchScopeValidator` when users may belong to a subset of branches and select an active branch via `X-Branch-ID`.

### 9. Performance Profile
Single immutable `MultiPlaneExecutionContext` + `ScopeNode` allocation per request; `0` reflection lookups.

### 10. Common Errors
- Forgetting `app.UseMultiPlaneContext()` before endpoint routing, leaving `.RequireExecutionPlane(...)` endpoints evaluating against `MultiPlaneExecutionContext.Empty` (`ExecutionPlane.Unspecified`) and returning `403 Forbidden`.

### 11. When to Use
Platforms combining Control-plane administration, Holding-company Tenant APIs, and M2M integrations in one service.

### 12. When NOT to Use
Simple single-plane tenant apps that only require `ITenantContext`.

---

## `EricksonLopez.MultiTenancy.AspNetCore.SignalRTenantIsolation.ValidateHubCallerScopeAsync`

### 1. Signature
```csharp
public static Result ValidateHubCallerScope(
    IMultiPlaneContext context,
    bool requireCompany = true,
    Guid? requestedBranchId = null);

public static ValueTask<Result> ValidateHubCallerScopeAsync(
    IMultiPlaneContext context,
    IBranchScopeValidator? branchValidator,
    bool requireCompany = true,
    Guid? requestedBranchId = null,
    CancellationToken cancellationToken = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `context` | `IMultiPlaneContext` | Caller's bound 5-Plane context. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |
| `branchValidator` | `IBranchScopeValidator?` | Optional validator checking whether the caller's tenant/company authorizes `requestedBranchId`. | Optional; may be `null` | `null` |
| `requireCompany` | `bool` | Requires non-empty `CompanyId` (`1:N` holding guard). | Requires non-empty `CompanyId` (`1:N` holding guard) | `true` |
| `requestedBranchId` | `Guid?` | Optional target branch ID when joining branch-scoped SignalR groups. | Optional; may be `null` | `null` |

### 3. Returns
`Result` / `ValueTask<Result>` (`Success` when authorized, `Failure` with `MultiPlaneErrors` otherwise). Also pairs with canonical group key builders (`TenantGroup`, `TenantUserGroup`, `TenantCompanyGroup`, `TenantCompanyBranchGroup`, `CompanyGroup`, `CompanyBranchGroup`, `UserGroup`).

### 4. Exceptions & Failure Contracts
- Throws `ArgumentNullException` if `context` is `null`; authorization failures return `Result.Failure`.
- `MultiTenantSignalRHubFilter` (`AddMultiTenantSignalR()`) automatically rejects hub connections/invocations lacking active tenant isolation with `HubException`.

### 5. Remarks
Eliminates cross-tenant SignalR group collisions by formatting deterministic hierarchical keys (`tenant:{tenantId}:company:{companyId}:branch:{branchId}`).

### 6. Basic Example
```csharp
using System;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;

string groupName = SignalRTenantIsolation.TenantCompanyBranchGroup(
    TenantId.Create("11111111-1111-1111-1111-111111111111"),
    Guid.NewGuid(),
    Guid.NewGuid());
```

### 7. Advanced Example
```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.Result;

public static ValueTask<Result> AuthorizeBranchStreamAsync(
    IMultiPlaneContext ctx,
    IBranchScopeValidator validator,
    Guid branchId,
    CancellationToken ct)
    => SignalRTenantIsolation.ValidateHubCallerScopeAsync(ctx, validator, requireCompany: true, branchId, ct);
```

### 8. Best Practices
- Always register `services.AddMultiTenantSignalR()` alongside `SignalRTenantIsolation` group naming helpers.

### 9. Performance Profile
Deterministic span/string formatting; `ValueTask<Result>` completes synchronously (`0` heap allocations) when branch validation is synchronous.

### 10. Common Errors
- Joining unprefixed SignalR groups like `"Branch-1"` instead of `SignalRTenantIsolation.TenantCompanyBranchGroup(...)`, leaking events across tenants sharing sequential IDs.

### 11. When to Use
Any ASP.NET Core SignalR hub serving notifications, POS updates, or telemetry across tenants/companies.

### 12. When NOT to Use
Non-SignalR HTTP endpoints — use `.RequireTenant()` and `.RequireExecutionPlane(...)` instead.

---

## `EricksonLopez.MultiTenancy.Authentication.TenantAuthenticationExtensions.AddPerTenantAuthentication<TTenant>`

### 1. Signature
```csharp
public static IServiceCollection AddPerTenantAuthentication<TTenant>(this IServiceCollection services)
    where TTenant : class, ITenantInfo;

public static IServiceCollection AddPerTenantAuthentication<TTenant>(
    this IServiceCollection services,
    Action<TenantAuthenticationOptions> configure)
    where TTenant : class, ITenantInfo;
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `services` | `IServiceCollection` | Service collection where ASP.NET Core Authentication is configured. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |
| `configure` | `Action<TenantAuthenticationOptions>` | Configures `IsolateCookieNamesPerTenant` and `DefaultSchemeSelector`. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |

### 3. Returns
`IServiceCollection` for fluent chaining.

### 4. Exceptions & Failure Contracts
- `TenantCookieAuthenticationEvents<TTenant>.SigningIn` embeds the current tenant claim; `ValidatePrincipal` rejects principals whose embedded `tenant_id` claim does not match the active request tenant (`RejectPrincipal()`).

### 5. Remarks
Neutralizes session-fixation and cookie replay attacks across subdomains (`tenant-a.app.com` cookie submitted to `tenant-b.app.com`).

### 6. Basic Example
```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Authentication;
using Microsoft.Extensions.DependencyInjection;

public static void ConfigureCookieAuth(IServiceCollection services)
{
    services.AddPerTenantAuthentication<TenantInfo>();
    services.AddScoped<TenantCookieAuthenticationEvents<TenantInfo>>();
}
```

### 7. Advanced Example
```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Authentication;
using Microsoft.Extensions.DependencyInjection;

public static void ConfigureDynamicSchemes(IServiceCollection services)
{
    services.AddPerTenantAuthentication<TenantInfo>(options =>
    {
        options.IsolateCookieNamesPerTenant = true;
        options.DefaultSchemeSelector = tenant =>
            tenant.Properties.TryGetValue("AuthScheme", out var scheme) ? scheme : null;
    });
}
```

### 8. Best Practices
- Pair `TenantCookieAuthenticationEvents<TTenant>` with `options.Cookie.HttpOnly = true`, `CookieSecurePolicy.Always`, and `IsolateCookieNamesPerTenant = true`.

### 9. Performance Profile
`O(1)` claim equality check in `ValidatePrincipal`.

### 10. Common Errors
- Registering `AddPerTenantAuthentication<TTenant>()` without configuring `options.EventsType = typeof(TenantCookieAuthenticationEvents<TTenant>)` on `.AddCookie(...)`.

### 11. When to Use
Multi-tenant applications using ASP.NET Core Cookie Authentication or per-tenant OIDC schemes.

### 12. When NOT to Use
Stateless JWT-only APIs with no cookie/OIDC scheme routing — `ClaimTenantResolutionStrategy` alone suffices.

---

## `EricksonLopez.MultiTenancy.Caching.TenantDistributedCacheDecorator.SetAsync`

### 1. Signature
```csharp
public Task SetAsync(
    string key,
    byte[] value,
    DistributedCacheEntryOptions options,
    CancellationToken token = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `key` | `string` | Logical unprefixed cache key; cannot be null or whitespace. | Logical unprefixed cache key; cannot be null or whitespace | None (required) |
| `value` | `byte[]` | Serialized payload bytes (`JsonSerializer.SerializeToUtf8Bytes(..., jsonTypeInfo)` for AOT). | Must satisfy contract type and state invariants | None (required) |
| `options` | `DistributedCacheEntryOptions` | Standard TTL/sliding expiration policy. | Must satisfy contract type and state invariants | None (required) |
| `token` | `CancellationToken` | Asynchronous cancellation token. | Cooperative cancellation token; checked before I/O or async waits | `default` (`CancellationToken.None`) |

### 3. Returns
`Task` completing when the partitioned entry `t:{tenantId:N}:{key}` is persisted to `_innerCache`.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentException` / `ArgumentNullException` for null/whitespace `key` or null `value`/`options`.
- Throws `TenantNotFoundException` or `TenantInactiveException` fail-closed if no active tenant is present on `ITenantContextAccessor`.

### 5. Remarks
Full `IDistributedCache` decorator (`Get`, `GetAsync`, `Set`, `SetAsync`, `Refresh`, `RefreshAsync`, `Remove`, `RemoveAsync`) registered as `Scoped` via `services.AddTenantDistributedCache()` / `AddMultiTenantDistributedCache()`.

### 6. Basic Example
```csharp
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;

public static Task SaveFlagAsync(IDistributedCache cache, CancellationToken ct)
    => cache.SetAsync("feature-flags", Encoding.UTF8.GetBytes("enabled"), new DistributedCacheEntryOptions(), ct);
```

### 7. Advanced Example
```csharp
using Microsoft.Extensions.DependencyInjection;

public static void RegisterRedisWithTenantPartitioning(IServiceCollection services)
{
    services.AddMultiTenancy();
    services.AddDistributedMemoryCache(); // Or AddStackExchangeRedisCache(...)
    services.AddTenantDistributedCache();
}
```

### 8. Best Practices
- Register the concrete `IDistributedCache` provider first, then call `AddTenantDistributedCache()`.

### 9. Performance Profile
`1` compact key prefix string allocation (`t:` + 32 hex chars + `:` + key.Length); zero reflection.

### 10. Common Errors
- Injecting `IDistributedCache` into a `Singleton` after calling `AddTenantDistributedCache()` (captive dependency blocked by `ELMT002`).

### 11. When to Use
Any tenant-specific data stored in a shared Redis/SQL `IDistributedCache`.

### 12. When NOT to Use
Global cross-tenant platform metadata (use `ExecutionPlane.Control` with an explicit non-decorated client or dedicated store).

---

## `EricksonLopez.MultiTenancy.Configuration.ConfigurationMultiTenancyBuilderExtensions.AddConfigurationTenantStore<TTenant>`

### 1. Signature
```csharp
public static IServiceCollection AddConfigurationTenantStore<TTenant>(
    this IServiceCollection services,
    Action<MultiTenancyOptions<TTenant>> configureOptions)
    where TTenant : class, ITenantInfo;
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `services` | `IServiceCollection` | Target DI container. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |
| `configureOptions` | `Action<MultiTenancyOptions<TTenant>>` | Populates `MultiTenancyOptions<TTenant>.Tenants` (`List<TTenant>`). | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |

### 3. Returns
`IServiceCollection` registering `ConfigurationTenantStore<TTenant>` as `ITenantStore<TTenant>` and `ITenantLookupStore<TTenant>`.

### 4. Exceptions & Failure Contracts
- Missing tenants return `Result.Failure<TTenant>(TenantErrors.NotFound(...))`.

### 5. Remarks
Reads changes dynamically via `IOptionsMonitor<MultiTenancyOptions<TTenant>>` and builds immutable lookup indices with atomic swaps on reload.

### 6. Basic Example
```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Configuration;
using Microsoft.Extensions.DependencyInjection;

public static void ConfigureStaticConfigStore(IServiceCollection services)
{
    services.AddConfigurationTenantStore<TenantInfo>(options =>
    {
        options.Tenants.Add(new TenantInfo(TenantId.Create("11111111-1111-1111-1111-111111111111"), "acme"));
    });
}
```

### 7. Advanced Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Configuration;
using Microsoft.Extensions.Options;

public static async Task StreamConfiguredAsync(IOptionsMonitor<MultiTenancyOptions<TenantInfo>> monitor, CancellationToken ct)
{
    using var store = new ConfigurationTenantStore<TenantInfo>(monitor);
    _ = await store.GetTenantByIdentifierAsync("acme", ct);
}
```

### 8. Best Practices
- Combine `ConfigurationTenantStore` with `AddConfiguration()` file reload for single-node edge deployments or small SaaS tiers.

### 9. Performance Profile
`O(1)` dictionary lookup over immutable reload snapshots (`0` lock contention on read path).

### 10. Common Errors
- Modifying `options.Tenants` dynamically from user requests instead of managing tenants in `PostgreSqlTenantStore` / `HttpRemoteTenantStore`.

### 11. When to Use
Small, config-driven tenant lists in `appsettings.json` or Kubernetes ConfigMaps.

### 12. When NOT to Use
Self-service SaaS platforms with thousands of dynamically provisioned tenants.

---

## `EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions.CreateTenantParameters`

### 1. Signature
```csharp
public static DynamicParameters CreateTenantParameters(
    this ITenantContext tenantContext,
    string parameterName = "TenantId");

public static DynamicParameters WithTenant(
    this DynamicParameters parameters,
    ITenantContext tenantContext,
    string parameterName = "TenantId");
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `tenantContext` | `ITenantContext` | Scoped context; reads `RequiredTenant.Id.Value`. | Scoped context; reads `RequiredTenant.Id.Value` | None (required) |
| `parameters` | `DynamicParameters` | Existing Dapper parameter bag enriched in-place by `WithTenant`. | Must satisfy contract type and state invariants | None (required) |
| `parameterName` | `string` | SQL parameter name (defaults to `"TenantId"`). | Non-null reference required (`ArgumentNullException` if `null`) | `"TenantId"` |

### 3. Returns
`DynamicParameters` containing `@TenantId` bound strictly as `DbType.Guid`.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentNullException` if `tenantContext` or `parameters` is `null`; `ArgumentException` if `parameterName` is whitespace.
- Throws `TenantNotFoundException` or `TenantInactiveException` fail-closed via `RequiredTenant` when context is missing or suspended.

### 5. Remarks
Recognized natively by `DapperWithoutTenantAnalyzer` (`ELMT003`). `OrganizationDapperExtensions` additionally offers `WithCompany`, `WithBranch`, and `WithOrganization`.

### 6. Basic Example
```csharp
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public static CommandDefinition BuildSelectCommand(ITenantContext ctx)
{
    var p = ctx.CreateTenantParameters();
    return new CommandDefinition("SELECT id FROM invoices WHERE tenant_id = @TenantId", p);
}
```

### 7. Advanced Example
```csharp
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public static DynamicParameters BuildOrgParameters(IOrganizationContext org)
    => new DynamicParameters().WithOrganization(org);
```

### 8. Best Practices
- Pass `new CommandDefinition(sql, parameters, cancellationToken: ct)` inline at Dapper call sites so `ELMT003` statically verifies `@TenantId` propagation.

### 9. Performance Profile
Reflection-free parameter binding; pair with `Dapper.AOT` or `DbDataReader` mappers when compiling with `PublishAot=true`.

### 10. Common Errors
- Overriding `parameterName` without configuring `dotnet_diagnostic.ELMT003.tenant_parameter_names` in `.editorconfig`.

### 11. When to Use
Every Dapper query or command targeting a tenant-scoped table (`Layer 1` Defense-in-Depth).

### 12. When NOT to Use
Platform-wide Control-plane tables lacking `tenant_id` columns (ensure Control plane uses `ExecutionPlane.Control` explicitly).

---

## `EricksonLopez.MultiTenancy.Dapper.MultiPlaneDapperExtensions.CreateMultiPlaneParameters`

### 1. Signature
```csharp
public static DynamicParameters CreateMultiPlaneParameters(
    this IMultiPlaneContext context,
    bool requireCompany = false,
    string tenantParam = "TenantId",
    string companyParam = "CompanyId",
    string branchParam = "BranchId");

public static DynamicParameters WithMultiPlaneContext(
    this DynamicParameters parameters,
    IMultiPlaneContext context,
    bool requireCompany = false,
    string tenantParam = "TenantId",
    string companyParam = "CompanyId",
    string branchParam = "BranchId");
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `context` | `IMultiPlaneContext` | Non-null active 5-Plane context. | Non-null active 5-Plane context | None (required) |
| `requireCompany` | `bool` | When `true`, throws `TenantNotFoundException` if `CompanyId` is null or `Guid.Empty`. | When `true`, throws `TenantNotFoundException` if `CompanyId` is null or `Guid.Empty` | `false` |
| `tenantParam` / `companyParam` / `branchParam` | `string` | SQL parameter names (`TenantId`, `CompanyId`, `BranchId`). | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |

### 3. Returns
`DynamicParameters` initialized with non-empty `@TenantId`, plus `@CompanyId` / `@BranchId` when present (`WithRequiredCompany` / `CreateCompanyParameters` bind strictly required holding companies).

### 4. Exceptions & Failure Contracts
- Throws `TenantNotFoundException` when `TenantId.IsEmpty` or `requireCompany && !HasCompanyContext`, and `InvalidOperationException` when `IMultiPlaneContext` violates `MultiPlaneContextValidator` topological invariants or a parameter collision is detected.

### 5. Remarks
Closes gaps between 5-Plane middleware validation and raw Dapper queries across holding hierarchies.

### 6. Basic Example
```csharp
using System;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

var ctx = MultiPlaneExecutionContext.ForHoldingCompany(TenantId.NewId(), Guid.NewGuid());
DynamicParameters parameters = ctx.CreateMultiPlaneParameters(requireCompany: true);
```

### 7. Advanced Example
```csharp
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public static DynamicParameters EnrichWithHolding(DynamicParameters existing, IMultiPlaneContext ctx)
    => existing.WithMultiPlaneContext(ctx, requireCompany: true);
```

### 8. Best Practices
- Set `requireCompany: true` inside all 1:N ERP company-ledger repositories.

### 9. Performance Profile
Reflection-free `DynamicParameters` population.

### 10. Common Errors
- Calling `CreateMultiPlaneParameters` under `ExecutionPlane.Control` where `TenantId` is intentionally empty (`InvalidOperationException` guard).

### 11. When to Use
Dapper repositories governed by `IMultiPlaneContext` and 1:N holding company partitioning.

### 12. When NOT to Use
Control-plane queries with no tenant/company column — use standard parameterized queries in `Control` plane handlers.

---

## `EricksonLopez.MultiTenancy.PostgreSql.PostgreSqlRlsExtensions.BeginTenantTransactionAsync`

### 1. Signature
```csharp
public static Task<DbTransaction> BeginTenantTransactionAsync(
    this DbConnection connection,
    ITenantContext tenantContext,
    IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
    string sessionVariable = DefaultTenantSessionVariable,
    CancellationToken cancellationToken = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connection` | `DbConnection` | PostgreSQL connection (auto-opened if closed; also has `NpgsqlConnection` overload). | Must satisfy contract type and state invariants | None (required) |
| `tenantContext` | `ITenantContext` | Active resolved tenant context (`RequiredTenant.Id`). | Active resolved tenant context (`RequiredTenant.Id`) | None (required) |
| `isolationLevel` | `IsolationLevel` | Database transaction isolation level. | Non-null reference required (`ArgumentNullException` if `null`) | `IsolationLevel.ReadCommitted` |
| `sessionVariable` | `string` | Regex-validated GUC name (default `"app.current_tenant_id"`). | Non-null reference required (`ArgumentNullException` if `null`) | `DefaultTenantSessionVariable` |

### 3. Returns
`Task<DbTransaction>` whose scope has atomically executed `SELECT set_config('app.current_tenant_id', @TenantId, true)`.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentException` if `sessionVariable` fails `^[a-zA-Z_][a-zA-Z0-9_]*\.[a-zA-Z_][a-zA-Z0-9_]*$` regex validation.
- Rolls back and disposes transaction cleanly if `set_config` fails.

### 5. Remarks
Uses PostgreSQL native `SET LOCAL` (`is_local = true`), ensuring connection pools never inherit stale GUC values (`ADR-009`). Sibling methods include `BeginDualTenantTransactionAsync`, `SetDualTenantContextAsync`, `SetScopedSessionContextAsync`, `PostgreSqlOrganizationRlsExtensions.BeginEnterpriseTransactionAsync`, and `PostgreSqlMultiPlaneRlsExtensions.BeginMultiPlaneWriteTransactionAsync`.

### 6. Basic Example
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.PostgreSql;

public static async Task RunRlsAsync(DbConnection conn, ITenantContext ctx, CancellationToken ct)
{
    await using var tx = await conn.BeginTenantTransactionAsync(ctx, IsolationLevel.ReadCommitted, cancellationToken: ct);
    await tx.CommitAsync(ct);
}
```

### 7. Advanced Example
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.PostgreSql;

public static async Task RunUnified5PlaneWriteAsync(DbConnection conn, IMultiPlaneContext plane, CancellationToken ct)
{
    await using var tx = await conn.BeginMultiPlaneWriteTransactionAsync(plane, IsolationLevel.ReadCommitted, cancellationToken: ct);
    await tx.CommitAsync(ct);
}
```

### 8. Best Practices
- Always connect using a `NOSUPERUSER NOBYPASSRLS` application role verified at startup via `PostgreSqlRolePrivilegeVerifier`.

### 9. Performance Profile
`1` transaction begin + `1` parameterized `set_config` command; use `PostgreSqlReadOnlyRlsBatchExtensions` for read paths needing `BEGIN READ ONLY` + `set_config` + `SELECT` pipelining.

### 10. Common Errors
- Using `SetDualTenantContextAsync(conn, companyId, tenantId, ct)` without a `DbTransaction` (`isLocal` defaults to `true`, throwing `InvalidOperationException`); pass `isLocal: false, transaction: null` only if explicitly scoping session-wide on a non-pooled dedicated connection.

### 11. When to Use
All transactional read/write PostgreSQL operations on RLS-protected tables.

### 12. When NOT to Use
High-fanout read-only queries where `QueryPageMultiPlaneReadOnlyAsync` or `QueryMultiPlaneReadOnlyAsync` eliminates roundtrips.

---

## `EricksonLopez.MultiTenancy.PostgreSql.PostgreSqlReadOnlyRlsBatchExtensions.QueryPageMultiPlaneReadOnlyAsync<T>`

### 1. Signature
```csharp
public static Task<MultiPlaneReadOnlyPageResult<T>> QueryPageMultiPlaneReadOnlyAsync<T>(
    this DbConnection connection,
    IMultiPlaneContext? context,
    string countSql,
    string itemsSql,
    object? parameters = null,
    int? commandTimeout = null,
    PostgreSqlMultiPlaneRlsOptions? options = null,
    CancellationToken cancellationToken = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connection` | `DbConnection` | Open or closed PostgreSQL connection. | Must satisfy contract type and state invariants | None (required) |
| `context` | `IMultiPlaneContext?` | Active 5-Plane context validated fail-closed via `MultiPlaneRlsWireContext.Resolve`. | Optional; may be `null` | None (required) |
| `countSql` | `string` | SQL query returning total scalar `long` row count. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |
| `itemsSql` | `string` | SQL query returning the page of `T` records. | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |

### 3. Returns
`Task<MultiPlaneReadOnlyPageResult<T>>` with `Items` (`IReadOnlyList<T>`) and `TotalCount` (`long`).

### 4. Exceptions & Failure Contracts
- Throws `InvalidOperationException` fail-closed when `context` fails multi-plane validation (e.g., `ExecutionPlane.Unspecified` when `FailClosedOnUnspecifiedPlane = true`, or contaminated `Control` context).
- Any PostgreSQL SQL mutation (`INSERT`/`UPDATE`/`DELETE`) fails inside the `READ ONLY` transaction.

### 5. Remarks
Consumes the `set_config` RLS prologue result set internally before materializing `TotalCount` and `Items`. Sibling APIs: `QueryMultiPlaneReadOnlyAsync<T>`, `QueryFirstOrDefaultMultiPlaneReadOnlyAsync<T>`, `QuerySingleMultiPlaneReadOnlyAsync<T>`, `ExecuteScalarMultiPlaneReadOnlyAsync<T>`, `StreamMultiPlaneReadOnlyAsync<T>`, `CreateMultiPlaneReadOnlyBatch`, and `ExecuteMultiPlaneReadOnlyBatchAsync<T>`.

### 6. Basic Example
```csharp
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.PostgreSql;

public static Task<MultiPlaneReadOnlyPageResult<string>> LoadPageAsync(
    DbConnection conn, IMultiPlaneContext ctx, CancellationToken ct)
    => conn.QueryPageMultiPlaneReadOnlyAsync<string>(
        ctx,
        "SELECT count(*) FROM invoices WHERE tenant_id = @TenantId",
        "SELECT number FROM invoices WHERE tenant_id = @TenantId LIMIT 20",
        new { TenantId = ctx.TenantId.Value },
        cancellationToken: ct);
```

### 7. Advanced Example
```csharp
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.PostgreSql;

public static IAsyncEnumerable<string> StreamActiveAsync(DbConnection conn, IMultiPlaneContext ctx, CancellationToken ct)
    => conn.StreamMultiPlaneReadOnlyAsync<string>(
        ctx,
        new CommandDefinition("SELECT number FROM invoices WHERE tenant_id = @TenantId", new { TenantId = ctx.TenantId.Value }, cancellationToken: ct),
        IsolationLevel.ReadCommitted,
        cancellationToken: ct);
```

### 8. Best Practices
- Pair explicit `@TenantId`/`@CompanyId` SQL filters inside `countSql`/`itemsSql` alongside RLS GUC enforcement for full Defense-in-Depth.

### 9. Performance Profile
Minimizes database roundtrips per query under PgBouncer transaction pooling (`1` pipelined batch vs `3` separate roundtrips).

### 10. Common Errors
- Mocking multi-result `DbDataReader` in tests without overriding `NextResult()`/`NextResultAsync()` (the RLS prologue occupies ResultSet 0).

### 11. When to Use
Paginated grids, dashboards, reporting queries, and streaming exports on PostgreSQL RLS tables.

### 12. When NOT to Use
Write commands (`INSERT`/`UPDATE`/`DELETE`) or `NpgsqlBatch` mocks against `FakeDbConnection` (which requires a real `NpgsqlConnection`).

---

## `EricksonLopez.MultiTenancy.PostgreSql.PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync`

### 1. Signature
```csharp
public static Result<string> VerifyConnectionString(string? connectionString, PostgreSqlRolePrivilegeOptions? options = null);
public static Task<Result<PostgreSqlRolePrivilegeReport>> VerifyRuntimeRoleAsync(DbConnection connection, PostgreSqlRolePrivilegeOptions? options = null, CancellationToken cancellationToken = default);
public static Task<PostgreSqlRolePrivilegeReport> EnsureLeastPrivilegeRoleAsync(DbConnection connection, PostgreSqlRolePrivilegeOptions? options = null, CancellationToken cancellationToken = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connection` | `DbConnection` | Active database connection checked against `pg_roles` and `pg_class`. | Must satisfy contract type and state invariants | None (required) |
| `options` | `PostgreSqlRolePrivilegeOptions?` | Optional `RequiredRoleMembership`, `ProhibitedUsernames`, and `CommandTimeoutSeconds`. | Optional `RequiredRoleMembership`, `ProhibitedUsernames`, and `CommandTimeoutSeconds` | `null` |

### 3. Returns
`PostgreSqlRolePrivilegeReport` (`CurrentRole`, `IsSuperuser`, `CanBypassRls`, `IsMemberOfRequiredRole`, `IsCompliant`, `ViolationReason`).

### 4. Exceptions & Failure Contracts
- `VerifyRuntimeRoleAsync` returns `Result.Failure<PostgreSqlRolePrivilegeReport>` on non-compliant roles.
- `EnsureLeastPrivilegeRoleAsync` throws `InvalidOperationException` on superusers, `BYPASSRLS`, unowned-table bypass, or missing role membership.

### 5. Remarks
Neutralizes silent PostgreSQL RLS bypass when operations accidentally configure superuser/owner credentials at deploy time. Complemented by `PostgreSqlRlsDiagnostics.EnsureStrictRlsCatalogAsync`.

### 6. Basic Example
```csharp
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.PostgreSql;

public static Task<PostgreSqlRolePrivilegeReport> GuardStartupAsync(DbConnection conn, CancellationToken ct)
    => PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync(conn, null, ct);
```

### 7. Advanced Example
```csharp
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.Result;

public static async Task<Result<PostgreSqlRolePrivilegeReport>> AuditConnectionAsync(
    string connStr, DbConnection conn, CancellationToken ct)
{
    var csCheck = PostgreSqlRolePrivilegeVerifier.VerifyConnectionString(connStr);
    if (csCheck.IsFailure) return Result.Failure<PostgreSqlRolePrivilegeReport>(csCheck.Error);

    return await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(
        conn,
        new PostgreSqlRolePrivilegeOptions { RequiredRoleMembership = "app_runtime" },
        ct);
}
```

### 8. Best Practices
- Invoke `VerifyConnectionString` during configuration validation and `EnsureLeastPrivilegeRoleAsync` before accepting HTTP traffic.

### 9. Performance Profile
Single startup catalog query (`pg_roles`, `pg_class`); zero ongoing request overhead.

### 10. Common Errors
- Using the same PostgreSQL migration owner role as the API runtime role — PostgreSQL table owners bypass RLS unless `FORCE ROW LEVEL SECURITY` is enabled AND a distinct `NOSUPERUSER NOBYPASSRLS` runtime role is used.

### 11. When to Use
Every production PostgreSQL multi-tenant startup probe and integration test fixture.

### 12. When NOT to Use
Schema migration bootstrap jobs executing `ExecutionPlane.Bootstrap` DDL migrations (which run under a separate administrative credential).

---

## `EricksonLopez.MultiTenancy.SqlServer.SqlServerSessionContextExtensions.BeginTenantTransactionAsync`

### 1. Signature
```csharp
public static Task<DbTransaction> BeginTenantTransactionAsync(
    this DbConnection connection,
    ITenantContext tenantContext,
    IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
    string sessionKey = DefaultTenantSessionKey,
    bool readOnly = false,
    CancellationToken cancellationToken = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connection` | `DbConnection` | SQL Server / Azure SQL connection (`SqlConnection` typed overload also provided). | Must satisfy contract type and state invariants | None (required) |
| `tenantContext` | `ITenantContext` | Active tenant context (`RequiredTenant.Id`). | Active tenant context (`RequiredTenant.Id`) | None (required) |
| `sessionKey` | `string` | `SESSION_CONTEXT` key name (default `"TenantId"`). | Non-null reference required (`ArgumentNullException` if `null`) | `DefaultTenantSessionKey` |
| `readOnly` | `bool` | Passes `@read_only` to `sp_set_session_context`; keep `false` on pooled connections. | Must satisfy contract type and state invariants | `false` |

### 3. Returns
`Task<DbTransaction>` wrapped in `TenantSessionTransaction` guaranteeing deterministic reset on `Commit`/`Rollback`/`DisposeAsync`.

### 4. Exceptions & Failure Contracts
- If `SESSION_CONTEXT` cleanup fails during transaction disposal, closes/severs the underlying `DbConnection` so no tainted socket re-enters the connection pool (`ADR-009`).
- Package sets `<IsAotCompatible>false</IsAotCompatible>` due to `Microsoft.Data.SqlClient`.

### 5. Remarks
Use `UnwrapTenantTransaction()` only if an external API requires the raw driver `SqlTransaction` handle while preserving cleanup ownership on the outer wrapper.

### 6. Basic Example
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.SqlServer;

public static async Task RunSqlServerAsync(DbConnection conn, ITenantContext ctx, CancellationToken ct)
{
    await using var tx = await conn.BeginTenantTransactionAsync(ctx, IsolationLevel.ReadCommitted, cancellationToken: ct);
    await tx.CommitAsync(ct);
}
```

### 7. Advanced Example
```csharp
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.SqlServer;

public static async Task ApplyAndResetAsync(DbConnection conn, DbTransaction tx, ITenantContext ctx, CancellationToken ct)
{
    await conn.SetTenantSessionContextAsync(tx, ctx, SqlServerSessionContextExtensions.DefaultTenantSessionKey, readOnly: false, ct);
    await conn.ResetTenantSessionContextAsync(tx, SqlServerSessionContextExtensions.DefaultTenantSessionKey, ct);
}
```

### 8. Best Practices
- Pair `sp_set_session_context` with `CREATE SECURITY POLICY ... WITH (STATE = ON)` `FILTER PREDICATE` and `BLOCK PREDICATE`.

### 9. Performance Profile
`1` lightweight stored procedure call (`sp_set_session_context`) on transaction begin and `1` on reset.

### 10. Common Errors
- Setting `readOnly: true` on pooled connections, causing the reset command on disposal to fail and forcing physical socket tear-down on every transaction.

### 11. When to Use
Shared SQL Server / Azure SQL databases using row-level `SECURITY POLICY` predicates.

### 12. When NOT to Use
Native AOT trimmed deployments (`PublishAot=true`) — `Microsoft.Data.SqlClient` is not AOT-compatible; choose PostgreSQL or SQLite instead.

---

## `EricksonLopez.MultiTenancy.MySql.MySqlTenantExtensions.BeginTenantTransactionAsync` & `MariaDbTenantExtensions`

### 1. Signature
```csharp
public static Task<DbTransaction> BeginTenantTransactionAsync(
    this DbConnection connection,
    ITenantContext tenantContext,
    IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
    string variableName = DefaultTenantVariableName,
    CancellationToken cancellationToken = default);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connection` | `DbConnection` | MySQL or MariaDB connection. | Must satisfy contract type and state invariants | None (required) |
| `tenantContext` | `ITenantContext` | Active tenant context (`RequiredTenant.Id`). | Active tenant context (`RequiredTenant.Id`) | None (required) |
| `variableName` | `string` | Regex-validated user session variable name (default `"app_tenant_id"`). | Non-null reference required (`ArgumentNullException` if `null`) | `DefaultTenantVariableName` |

### 3. Returns
`Task<DbTransaction>` wrapped in `MySqlTenantSessionTransaction` / `MariaDbTenantSessionTransaction`.

### 4. Exceptions & Failure Contracts
- Validates `variableName` against injection; severs physical socket on disposal if clearing `SET @app_tenant_id = NULL` fails.

### 5. Remarks
Full Native AOT compatibility (`IsAotCompatible=true`).

### 6. Basic Example
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.MySql;

public static async Task RunMySqlAsync(DbConnection conn, ITenantContext ctx, CancellationToken ct)
{
    await using var tx = await conn.BeginTenantTransactionAsync(ctx, IsolationLevel.ReadCommitted, cancellationToken: ct);
    await tx.CommitAsync(ct);
}
```

### 7. Advanced Example
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.MariaDb;

public static async Task RunMariaDbAsync(DbConnection conn, ITenantContext ctx, CancellationToken ct)
{
    await using var tx = await conn.BeginTenantTransactionAsync(ctx, IsolationLevel.ReadCommitted, MariaDbTenantExtensions.DefaultTenantVariableName, ct);
    await tx.CommitAsync(ct);
}
```

### 8. Best Practices
- Always couple `@app_tenant_id` with `SQL SECURITY INVOKER` views (`WITH CASCADED CHECK OPTION`) and explicit `WHERE tenant_id = @TenantId` Dapper filters.

### 9. Performance Profile
Lightweight `SET @var = @Val` / `SET @var = NULL` roundtrips; zero reflection.

### 10. Common Errors
- Relying on session variables without `SQL SECURITY INVOKER` views or Dapper parameters (`MySQL`/`MariaDB` lack native table RLS).

### 11. When to Use
Shared MySQL or MariaDB deployments.

### 12. When NOT to Use
Greenfield architectures requiring kernel-enforced `FORCE ROW LEVEL SECURITY` — prefer PostgreSQL.

---

## `EricksonLopez.MultiTenancy.Oracle.OracleVpdExtensions.BeginTenantTransactionAsync`

### 1. Signature
```csharp
public static Task<DbTransaction> BeginTenantTransactionAsync<TConnection>(
    this TConnection connection,
    ITenantContext tenantContext,
    IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
    bool setClientIdProperty = true,
    CancellationToken cancellationToken = default)
    where TConnection : DbConnection;
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connection` | `TConnection` / `DbConnection` | Oracle database connection. | Must satisfy contract type and state invariants | None (required) |
| `tenantContext` | `ITenantContext` | Active tenant context whose `Id` is `<= 64` bytes (`MaxClientIdentifierBytes`). | Active tenant context whose `Id` is `<= 64` bytes (`MaxClientIdentifierBytes`) | None (required) |
| `setClientIdProperty` | `bool` | Populates `OracleConnection.ClientId` property alongside `DBMS_SESSION.SET_IDENTIFIER`. | Must satisfy contract type and state invariants | `true` |

### 3. Returns
`Task<DbTransaction>` wrapped in `OracleTenantSessionTransaction`.

### 4. Exceptions & Failure Contracts
- Rejects identifiers exceeding `MaxClientIdentifierBytes = 64` (`ArgumentException`).
- Clears `DBMS_SESSION.CLEAR_IDENTIFIER` on dispose, severing connection if cleanup fails. `IsAotCompatible=false` due to upstream Oracle driver.

### 5. Remarks
Supports generic `TConnection : DbConnection` overloads alongside non-generic `DbConnection` to avoid overload ambiguity across dialects.

### 6. Basic Example
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Oracle;

public static async Task RunOracleAsync(DbConnection conn, ITenantContext ctx, CancellationToken ct)
{
    await using var tx = await conn.BeginTenantTransactionAsync(ctx, IsolationLevel.ReadCommitted, cancellationToken: ct);
    await tx.CommitAsync(ct);
}
```

### 7. Advanced Example
```csharp
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Oracle;

public static Task ApplyVpdIdentifierAsync(DbConnection conn, DbTransaction tx, ITenantContext ctx, CancellationToken ct)
    => conn.SetTenantVpdIdentifierAsync(tx, ctx.RequiredTenant.Id.ToString(), setClientIdProperty: true, ct);
```

### 8. Best Practices
- Match Oracle VPD `DBMS_RLS.ADD_POLICY` predicates strictly to `SYS_CONTEXT('USERENV', 'CLIENT_IDENTIFIER')`.

### 9. Performance Profile
`1` PL/SQL `DBMS_SESSION` invocation per transaction boundary.

### 10. Common Errors
- Passing custom tenant strings `> 64` UTF-8 bytes into `SetTenantVpdIdentifierAsync`.

### 11. When to Use
Enterprise Oracle databases protected by Virtual Private Database (VPD) policies.

### 12. When NOT to Use
Native AOT trimmed applications (`Oracle.ManagedDataAccess.Core` disables AOT trimming).

---

## `EricksonLopez.MultiTenancy.Sqlite.SqliteTenantConnectionFactory.CreateConnection`

### 1. Signature
```csharp
public SqliteTenantConnectionFactory(
    string connectionStringTemplate,
    Func<string, DbConnection>? connectionFactory = null);
public string BuildConnectionString(ITenantInfo tenant);
public DbConnection CreateConnection(ITenantInfo tenant);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `connectionStringTemplate` | `string` | Template supporting `{TenantId}` and `{Name}` tokens (e.g., `"Data Source=tenants/{TenantId}_{Name}.db;Pooling=False"`). | Non-null reference required (`ArgumentNullException` if `null`) | None (required) |
| `tenant` | `ITenantInfo` | Non-null tenant metadata. Uses `tenant.ConnectionString` directly if non-empty, otherwise interpolates the template safely. | Non-null tenant metadata; Uses `tenant.ConnectionString` directly if non-empty, otherwise interpolates the template safely | None (required) |

### 3. Returns
`DbConnection` (`SqliteConnection` by default) pointing to the tenant's isolated SQLite database file with parent directory created.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentException` on path traversal segments (`..`, separators in `{Name}`, reserved Windows device names) or invalid `SqliteConnectionStringBuilder` keywords; throws `TenantNotFoundException` or `TenantInactiveException` when the tenant ID is empty or inactive.

### 5. Remarks
Complements `SqliteTenantExtensions.BeginTenantTransactionAsync` (`temp._current_tenant` shared-DB scoping). Full Native AOT compatibility (`IsAotCompatible=true`).

### 6. Basic Example
```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Sqlite;

var factory = new SqliteTenantConnectionFactory("Data Source=data/{TenantId}_{Name}.db;Pooling=False");
var tenant = new TenantInfo(TenantId.NewId(), "acme", connectionString: null, isActive: true);
using var conn = factory.CreateConnection(tenant);
```

### 7. Advanced Example
```csharp
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Sqlite;

public static async Task RunSharedTempTableAsync(DbConnection sqliteConn, ITenantContext ctx, CancellationToken ct)
{
    await using var tx = await sqliteConn.BeginTenantTransactionAsync(ctx, IsolationLevel.ReadCommitted, ct);
    await tx.CommitAsync(ct);
}
```

### 8. Best Practices
- Leave `tenant.ConnectionString` `null` when using the `{TenantId}` file template, and set `Pooling=False` when deleting temporary files cleanly.

### 9. Performance Profile
`O(1)` path formatting + parent directory check; `0` reflection.

### 10. Common Errors
- Passing a `TenantInfo` containing a PostgreSQL `Host=...` connection string into `SqliteTenantConnectionFactory`, which fails `SqliteConnectionStringBuilder` parsing.

### 11. When to Use
Edge computing nodes, desktop multi-workspace storage, and fast file/in-memory integration tests.

### 12. When NOT to Use
Multi-writer concurrent web clusters sharing network storage — prefer PostgreSQL with `SET LOCAL` RLS.

---

## `EricksonLopez.MultiTenancy.OpenTelemetry.TenantActivityExtensions.EnrichWithTenant`

### 1. Signature
```csharp
public static Activity? EnrichWithTenant(this Activity? activity, ITenantContext? tenantContext);
public static void EnrichCurrentActivity(ITenantContext? tenantContext);
public static Activity? RecordTenantResolutionFailure(this Activity? activity, Error error, string? strategyName = null);
public static Activity? SetTenantBaggage(this Activity? activity, TenantId tenantId);
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `activity` | `Activity?` | Target `System.Diagnostics.Activity` span (safe no-op if `null`). | Optional; may be `null` | None (required) |
| `tenantContext` | `ITenantContext?` | Current tenant context tagging `tenant.id`, `tenant.name`, `tenant.source`, and `tenant.is_active`. | Optional; may be `null` | None (required) |

### 3. Returns
The enriched `Activity?` for fluent chaining.

### 4. Exceptions & Failure Contracts
- Throws `ArgumentNullException` if `error` is `null` in `RecordTenantResolutionFailure`; safe no-op when `activity` is `null` or `!tenantContext.IsResolved`.

### 5. Remarks
Paired with `TenantActivitySource.ActivitySourceName` (`"EricksonLopez.MultiTenancy"`), `TenantMetrics` (`MeterName = "EricksonLopez.MultiTenancy"`, `MeterVersion = "3.1.0"`, preserved instrumentation ABI constant), and `ITenantTraceEnricher`. `SetTenantBaggage` is opt-in so `tenant.id` is never leaked silently to third-party outbound HTTP destinations.

### 6. Basic Example
```csharp
using System.Diagnostics;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.OpenTelemetry;

public static void TagSpan(ITenantContext context)
    => Activity.Current.EnrichWithTenant(context);
```

### 7. Advanced Example
```csharp
using System.Diagnostics;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.OpenTelemetry;

public static void PropagateTrustedInternalHop(Activity? span, ITenantContext ctx)
{
    span.EnrichWithTenant(ctx);
    if (ctx.IsResolved)
    {
        span.SetTenantBaggage(ctx.RequiredTenant.Id);
    }
    TenantMetrics.RecordResolutionSuccess("Claim", TenantResolutionSource.JwtClaim, 0.8);
}
```

### 8. Best Practices
- Register both `.AddSource(TenantActivitySource.ActivitySourceName)` and `.AddMeter(TenantMetrics.MeterName)` in `OpenTelemetry` startup configuration.

### 9. Performance Profile
`0 B` overhead when telemetry listeners are disabled (`activity == null`).

### 10. Common Errors
- Emitting `tenant.id` as a Prometheus metric label instead of keeping it on spans/traces (causing unbounded metric cardinality).

### 11. When to Use
Distributed tracing, resolution latency histograms, and ADR-008 conflict alerting.

### 12. When NOT to Use
Never invoke `SetTenantBaggage` on spans making calls to untrusted external vendor APIs.

---

## `EricksonLopez.MultiTenancy.Testing.MultiPlaneContextBuilder.Build`

### 1. Signature
```csharp
public MultiPlaneContextBuilder AsControlPlane(Guid? operatorUserId = null);
public MultiPlaneContextBuilder AsTenantPlane(TenantId tenantId, Guid? userId = null);
public MultiPlaneContextBuilder AsHoldingCompanyPlane(TenantId tenantId, Guid companyId, Guid? branchId = null, Guid? userId = null);
public MultiPlaneContextBuilder AsM2MPlane(TenantId tenantId, Guid servicePrincipalId, Guid? companyId = null);
public MultiPlaneContextBuilder AsBootstrapPlane();
public TestMultiPlaneContext Build();
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `tenantId` / `companyId` / `branchId` / `userId` / `servicePrincipalId` | `TenantId` / `Guid?` | Organizational and identity values configured on the test double. | Optional; may be `null` | None (required) |

### 3. Returns
`TestMultiPlaneContext` implementing both `IMultiPlaneContext` and `IMultiPlaneContextAccessor` (`BeginScope`, `Reset`).

### 4. Exceptions & Failure Contracts
- Preserves exact fail-closed validation compatibility with `MultiPlaneContextValidator` and `MultiPlanePostgresContainerFixture` (`BuildLeastPrivilegeRoleBootstrapSql`, `ProvisionLeastPrivilegeRoleAsync`).

### 5. Remarks
Complements `TenantContextBuilder`, `FakeTenantStore`, `FakeTenantResolutionStrategy`, and `FakeDbConnection` / `FakeDbCommand` / `FakeDbDataReader` / `FakeDbTransaction`.

### 6. Basic Example
```csharp
using System;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Testing;

TestMultiPlaneContext planeCtx = new MultiPlaneContextBuilder()
    .AsHoldingCompanyPlane(TenantId.NewId(), Guid.NewGuid())
    .WithCorrelationId("test-01")
    .Build();
```

### 7. Advanced Example
```csharp
using EricksonLopez.MultiTenancy.Testing;

string bootstrapSql = MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql("app_user");
string runtimeCs = MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString("Host=localhost;Database=app;Username=bootstrap_admin;Password=secret"); // Replaces Username/Password with least-privilege AppRoleName (NOSUPERUSER NOBYPASSRLS)
```

### 8. Best Practices
- Use `MultiPlanePostgresContainerFixture` in integration tests so `FORCE ROW LEVEL SECURITY` actually executes under a non-superuser role (`NOSUPERUSER NOBYPASSRLS`).

### 9. Performance Profile
Instant in-memory setup (`< 1 us`); zero Docker dependency for `FakeDbConnection` unit suites.

### 10. Common Errors
- Testing `TenantContextBuilder.AsInactive().BuildContext().IsResolved` expecting `true` — inactive tenants intentionally return `IsResolved == false`.

### 11. When to Use
Unit and integration test projects validating domain handlers, Dapper parameters, and PostgreSQL RLS policies.

### 12. When NOT to Use
Never reference `EricksonLopez.MultiTenancy.Testing` in production runtime deployments.

---

## `EricksonLopez.MultiTenancy.Analyzers` (`ELMT001`–`ELMT004`)

### 1. Signature
```csharp
// Compile-time Roslyn DiagnosticAnalyzers & CodeFixProviders (netstandard2.0)
public const string TenantContextStaticFieldAnalyzer.DiagnosticId = "ELMT001";
public const string TenantContextInSingletonAnalyzer.DiagnosticId = "ELMT002";
public const string DapperWithoutTenantAnalyzer.DiagnosticId = "ELMT003";
public const string SuperuserConnectionStringAnalyzer.DiagnosticId = "ELMT004";
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `dotnet_diagnostic.ELMT003.tenant_parameter_names` | `.editorconfig` key | Comma-separated custom SQL tenant parameter names recognized by `ELMT003`. | Must satisfy contract type and state invariants | None (required) |

### 3. Returns
Compiler diagnostics (`DiagnosticSeverity.Warning` by default; escalated to errors under `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`) plus Roslyn CodeFixes for `ELMT001` and `ELMT003`.

### 4. Exceptions & Failure Contracts
- `ELMT001`: Flags non-`Empty` `static` fields or properties of type `TenantInfo`, `ITenantInfo`, `ITenantContext`, `IMultiPlaneContext`, etc.
- `ELMT002`: Flags scoped tenant/multi-plane dependencies injected into `AddSingleton`, caches, or `BackgroundService`/`IHostedService` (including C# primary constructors).
- `ELMT003`: Flags Dapper extension calls in tenant-aware types lacking inline `CommandDefinition` / `DynamicParameters` tenant binding.
- `ELMT004`: Flags hardcoded or configured database superuser credentials (`postgres`, `sa`, `root`, `sys`, `system`).

### 5. Remarks
Ships with `<DevelopmentDependency>true</DevelopmentDependency>` and zero runtime dependencies (`netstandard2.0`). Reference directly from consuming projects via NuGet or `<ProjectReference ... OutputItemType="Analyzer" ReferenceOutputAssembly="false" />`.

### 6. Basic Example
```xml
<!-- Enforce ELMT001-ELMT004 as compile-time errors -->
<PropertyGroup>
  <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
</PropertyGroup>
```

### 7. Advanced Example
```ini
# .editorconfig customization for legacy column parameter naming
dotnet_diagnostic.ELMT003.tenant_parameter_names = TenantId,CompanyTenantId
```

### 8. Best Practices
- Always pass `new CommandDefinition(sql, parameters, cancellationToken: ct)` inline at Dapper call sites so `ELMT003` verifies `parameters` without false positives.

### 9. Performance Profile
Incremental Roslyn symbol analysis runs strictly at compile time (`0 B` runtime overhead).

### 10. Common Errors
- Storing `SeedTenants.Acme` as a `static` property (`ELMT001`) instead of a factory method `CreateAcme()`, or storing `new CommandDefinition(...)` in a local variable before passing it to Dapper (`ELMT003`).

### 11. When to Use
Every .NET project consuming `EricksonLopez.MultiTenancy` or database dialect packages.

### 12. When NOT to Use
Non-database, pure DTO contract assemblies (no harm in referencing, but `ELMT003`/`ELMT004` only activate on Dapper/connection usages).
