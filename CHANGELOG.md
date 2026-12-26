# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [3.0.0] - 2026-12-26
### Breaking Changes

- **BC-018: Replaced `SqliteTenantConnectionFactory(string)` with Explicit AOT-Safe Factory Overload and Removed `Assembly.Load` Reflection**
  - **Component**: `SqliteTenantConnectionFactory` (`src/EricksonLopez.MultiTenancy.Sqlite/SqliteTenantConnectionFactory.cs:46-57`)
  - **Previous State**: Exposed the 1-parameter constructor `SqliteTenantConnectionFactory(string)` and dynamically loaded SQLite providers via `Assembly.Load` when no factory delegate was configured.
  - **Current State**: Replaces `SqliteTenantConnectionFactory(string)` with `SqliteTenantConnectionFactory(string connectionStringTemplate, Func<string, DbConnection>? connectionFactory = null)` defaulting to direct `new SqliteConnection(cs)` instantiation with zero reflection.
  - **Impact**: Binary breaking change (`CP0002` / `MissingMethodException`) for pre-compiled assemblies targeting the `v2.0.0` 1-parameter constructor without recompilation; source-compatible upon recompilation.
  - **Migration**: Recompile consuming assemblies against `v3.0.0`, or supply an explicit factory delegate `cs => new SqliteConnection(cs)` if customizing `DbConnection` creation.
    ```csharp
    using System.Data.Common;
    using EricksonLopez.MultiTenancy.Sqlite;
    using Microsoft.Data.Sqlite;

    // Before: 1-parameter constructor relied on dynamic Assembly.Load fallback
    // var factory = new SqliteTenantConnectionFactory("Data Source=data/{TenantId}.db;");

    // After: Recompile against v3.0.0 or supply explicit AOT-safe DbConnection factory
    var factory = new SqliteTenantConnectionFactory(
        "Data Source=data/{TenantId}.db;",
        static cs => new SqliteConnection(cs));
    ```

- **BC-019: `TestTenantContext.RequiredTenant` Enforces `TenantNotFoundException` and `TenantInactiveException` Contract Parity**
  - **Component**: `TestTenantContext` (`src/EricksonLopez.MultiTenancy.Testing/TestTenantContext.cs:26-49`)
  - **Previous State**: `TestTenantContext` in `EricksonLopez.MultiTenancy.Testing` did not enforce `TenantInactiveException` when constructed with an inactive tenant or `TenantNotFoundException` on `Guid.Empty` tenant identifiers.
  - **Current State**: `TestTenantContext.RequiredTenant` throws `TenantNotFoundException` when `Tenant is null` or `Tenant.Id.IsEmpty`, and throws `TenantInactiveException` when `!Tenant.IsActive`.
  - **Impact**: Unit tests accessing `.RequiredTenant` on a `TestTenantContext` holding an inactive or empty-ID tenant throw `TenantInactiveException` or `TenantNotFoundException`.
  - **Migration**: Set `isActive: true` with a non-empty `TenantId` in test fixtures expecting active tenant context, or assert `TenantInactiveException` when validating inactive tenant handling.
    ```csharp
    using EricksonLopez.MultiTenancy;
    using EricksonLopez.MultiTenancy.Testing;

    // Before: Inactive test tenant did not throw TenantInactiveException on RequiredTenant
    var legacyTenant = new TenantInfo(TenantId.NewId(), "Test", isActive: false);

    // After: Set isActive: true for active test fixtures
    var activeTenant = new TenantInfo(TenantId.NewId(), "Test", isActive: true);
    var context = new TestTenantContext(activeTenant);
    ITenantInfo required = context.RequiredTenant;
    ```

- **BC-020: `SqliteTenantExtensions.SetTenantContextAsync` and `SqliteTenantConnectionFactory` Enforce Fail-Closed Tenant, Slug, URI, and Path Traversal Guards (`P0-03`)**
  - **Component**: `SqliteTenantExtensions.SetTenantContextAsync` (`src/EricksonLopez.MultiTenancy.Sqlite/SqliteTenantExtensions.cs:30-55`), `SqliteTenantConnectionFactory` (`src/EricksonLopez.MultiTenancy.Sqlite/SqliteTenantConnectionFactory.cs:60-145`)
  - **Previous State**: `SetTenantContextAsync` accepted `ITenantInfo` instances with `Guid.Empty`, and `SqliteTenantConnectionFactory` only checked basic `..` / `/` / `\` characters on `{Name}` templates without rejecting inactive tenants, Windows reserved device names, UNC paths, or remote `file:` URI authorities.
  - **Current State**: Validates `tenant.Id != Guid.Empty` (`TenantNotFoundException`), `tenant.IsActive` (`TenantInactiveException`), strict slug regex + reserved device name rejection on `{Name}`, and prohibits UNC paths, remote `file:` URI authorities, and traversal outside the template directory (`ArgumentException`).
  - **Impact**: Invoking SQLite tenant resolution or session context setup with empty IDs, inactive tenants, non-slug `{Name}` values, or UNC/remote `file:` paths fails fast with `TenantNotFoundException`, `TenantInactiveException`, or `ArgumentException`.
  - **Migration**: Ensure tenants are active with valid non-empty `TenantId` values and alphanumeric/hyphen/underscore `{Name}` slugs (or prefer `{TenantId}` in SQLite templates).
    ```csharp
    using EricksonLopez.MultiTenancy;
    using EricksonLopez.MultiTenancy.Sqlite;

    // Before: Template using {Name} without active/slug guarantees
    // var factory = new SqliteTenantConnectionFactory("Data Source=tenants/{Name}.db;");

    // After: Prefer immutable {TenantId} and active tenant metadata
    var factory = new SqliteTenantConnectionFactory("Data Source=tenants/{TenantId}.db;");
    var tenant = new TenantInfo(TenantId.NewId(), "acme-corp", isActive: true);
    using var connection = factory.CreateConnection(tenant);
    ```

- **BC-021: `EricksonLopez.MultiTenancy.Analyzers` Package Layout Moved from `lib/netstandard2.0/` to `analyzers/dotnet/cs/` (`PKV006`)**
  - **Component**: `EricksonLopez.MultiTenancy.Analyzers` (`src/EricksonLopez.MultiTenancy.Analyzers/EricksonLopez.MultiTenancy.Analyzers.csproj:1-37`)
  - **Previous State**: `v2.0.0` inadvertently shipped `EricksonLopez.MultiTenancy.Analyzers.dll` inside `lib/netstandard2.0/`.
  - **Current State**: Sets `IncludeBuildOutput=false`, `DevelopmentDependency=true`, and `SuppressDependenciesWhenPacking=true`, packing the Roslyn analyzer strictly under `analyzers/dotnet/cs/`.
  - **Impact**: Package validation reports `PKV006` (`netstandard2.0` removed from `lib/`) against `v2.0.0`; consumers no longer receive unintended runtime compile/ref assets from the analyzer package.
  - **Migration**: Reference `EricksonLopez.MultiTenancy.Analyzers` as a development/analyzer dependency (`PrivateAssets="all"`).
    ```xml
    <!-- Before: Analyzer assembly leaked into lib/netstandard2.0 runtime assets -->
    <PackageReference Include="EricksonLopez.MultiTenancy.Analyzers" Version="2.0.0" />

    <!-- After: Consume strictly as an analyzer development dependency -->
    <PackageReference Include="EricksonLopez.MultiTenancy.Analyzers" Version="3.0.0" PrivateAssets="all" />
    ```

- **BC-022: `EricksonLopez.Result` Dependency Upgraded to `4.0.0`**
  - **Component**: `EricksonLopez.MultiTenancy.Abstractions` (`Directory.Packages.props:12`)
  - **Previous State**: `v2.0.0` depended on `EricksonLopez.Result` `3.0.0`.
  - **Current State**: Upgraded to `EricksonLopez.Result` `4.0.0` (aligning all domain/infrastructure `Result` & `Result<T>` contracts, `RESULT001` reference-type compliance, and removal of `Result.Ok`/`Result.Fail` aliases).
  - **Impact**: Consuming applications must resolve `EricksonLopez.Result >= 4.0.0` and adhere to `4.0.0` initialization and error factory contracts.
  - **Migration**: Upgrade `EricksonLopez.Result` references to `4.0.0` and replace any legacy `Result.Ok`/`Result.Fail` calls with `Result.Success`/`Result.Failure`.
    ```csharp
    using EricksonLopez.MultiTenancy;
    using EricksonLopez.Result;

    // Before: EricksonLopez.Result 3.0.0 factory aliases
    // Result<TenantInfo> resolved = Result<TenantInfo>.Ok(tenant);

    // After: Aligned with EricksonLopez.Result 4.0.0 canonical factory methods
    Result<TenantInfo> resolved = Result<TenantInfo>.Success(tenant);
    ```

- **BC-023: Pure `.NET 10 LTS` (`net10.0`) Runtime Target Floor Across All 15 Runtime Packages (Dropped `net8.0` and `net9.0`)**
  - **Component**: All 15 runtime packages (`src/EricksonLopez.MultiTenancy.Abstractions/EricksonLopez.MultiTenancy.Abstractions.csproj:1-13`, `Directory.Build.props:25-35`)
  - **Previous State**: `v2.0.0` multi-targeted `net8.0;net9.0` (and `Directory.Build.props` targeted EOL runtime TFMs).
  - **Current State**: Consolidated all 15 runtime and testing packages exclusively onto `.NET 10.0 LTS` (`net10.0`, `LangVersion 14.0`, `AnalysisLevel 10.0-recommended`), preserving `netstandard2.0` exclusively on `EricksonLopez.MultiTenancy.Analyzers`.
  - **Impact**: Applications targeting `net8.0` or `net9.0` cannot consume `3.0.0` packages.
  - **Migration**: Upgrade consuming projects to `net10.0` before upgrading `EricksonLopez.MultiTenancy.*` to `3.0.0`.
    ```xml
    <!-- Before: Multi-targeted net8.0 and net9.0 runtime frameworks -->
    <TargetFrameworks>net8.0;net9.0</TargetFrameworks>

    <!-- After: Pure .NET 10 LTS target framework -->
    <TargetFramework>net10.0</TargetFramework>
    ```

- **BC-024: `TenantResolutionMiddleware` Enforces `RejectInactiveTenants = true` (HTTP 403) and Backing-Store Fault Fail-Closed HTTP 503**
  - **Component**: `TenantResolutionMiddlewareOptions` (`src/EricksonLopez.MultiTenancy.AspNetCore/Options/TenantResolutionMiddlewareOptions.cs:25-35`), `TenantResolutionMiddleware` (`src/EricksonLopez.MultiTenancy.AspNetCore/TenantResolutionMiddleware.cs:245-310`)
  - **Previous State**: `TenantResolutionMiddleware` allowed resolved inactive tenants to pass through the middleware (throwing `TenantInactiveException` only if `RequiredTenant` was read later) and treated backing-store errors uniformly with missing tenants.
  - **Current State**: Added `RejectInactiveTenants` defaulting to `true` (returning HTTP 403 Forbidden for inactive resolved tenants unless `[AllowAnonymousTenant]` is present) and returns HTTP 503 Service Unavailable when `ITenantStore` fails with `ErrorType.Failure`.
  - **Impact**: Requests targeting suspended/inactive tenants are terminated with HTTP 403 at middleware entry, and store outages fail closed with HTTP 503 instead of HTTP 404.
  - **Migration**: Handle HTTP 403/503 responses for inactive tenants or store outages, or opt out explicitly via `options.RejectInactiveTenants = false` where downstream controllers inspect `Tenant.IsActive`.
    ```csharp
    using EricksonLopez.MultiTenancy.AspNetCore;
    using Microsoft.Extensions.DependencyInjection;

    // Before: Middleware passed inactive tenants through to endpoint handlers
    services.AddAspNetCoreMultiTenancy();

    // After: RejectInactiveTenants = true by default; opt out only if endpoints inspect inactive state
    services.AddAspNetCoreMultiTenancy(options =>
    {
        options.RejectInactiveTenants = false;
    });
    ```

- **BC-025: `TenantInfo.Properties` Defensive `ReadOnlyDictionary` Copy and `ConnectionString` Redaction in `TenantInfo.ToString()`**
  - **Component**: `TenantInfo` (`src/EricksonLopez.MultiTenancy.Abstractions/TenantInfo.cs:14-90`)
  - **Previous State**: `TenantInfo.Properties` stored caller-provided dictionary instances directly (`= new Dictionary<string, string>()`), allowing post-construction mutation, and record `ToString()` emitted raw `ConnectionString` secrets in plaintext.
  - **Current State**: `TenantInfo.Properties` defensively copies into an immutable `ReadOnlyDictionary<string, string>` on initialization, and `PrintMembers(StringBuilder)` emits `"[REDACTED]"` whenever `ConnectionString` is non-empty.
  - **Impact**: Callers mutating the source dictionary after constructing `TenantInfo` or downcasting `Properties` to `Dictionary<string, string>` will not mutate `TenantInfo` (or will fail casts), and diagnostics asserting raw `ConnectionString` inside `TenantInfo.ToString()` now observe `"[REDACTED]"`.
  - **Migration**: Create a new `TenantInfo` via `with { Properties = ... }` to update metadata, and read `tenant.ConnectionString` directly (never `ToString()`) when passing connection strings to database drivers.
    ```csharp
    using System.Collections.Generic;
    using EricksonLopez.MultiTenancy;

    // Before: Downcasting Properties or reading ConnectionString via record ToString()
    // var mutable = (Dictionary<string, string>)tenant.Properties;

    // After: Read immutable Properties or use 'with' expression; read ConnectionString directly
    var updated = tenant with { Properties = new Dictionary<string, string> { ["tier"] = "enterprise" } };
    string? connStr = updated.ConnectionString;
    ```

- **BC-026: `TenantId.NewId()` Emits RFC 9562 UUIDv7 (`Guid.CreateVersion7()`) and `TenantId.Equals(object)` NRT Contract Updated**
  - **Component**: `TenantId` (`src/EricksonLopez.MultiTenancy.Abstractions/TenantId.cs:210-220`, `src/EricksonLopez.MultiTenancy.Abstractions/PublicAPI.Unshipped.txt:60-79`)
  - **Previous State**: `TenantId.NewId()` generated random UUIDv4 identifiers via `Guid.NewGuid()` and `TenantId.Equals` used older NRT annotations in `PublicAPI.Shipped.txt`.
  - **Current State**: `TenantId.NewId()` generates time-ordered RFC 9562 UUIDv7 identifiers via `Guid.CreateVersion7()`, and `TenantId.Equals(object)` NRT contract was updated (`~override EricksonLopez.MultiTenancy.TenantId.Equals(object obj) -> bool`) alongside `IFormattable`/`ISpanFormattable`/`IUtf8SpanFormattable`.
  - **Impact**: Newly generated `TenantId` values encode a 48-bit Unix millisecond timestamp (UUID version nibble `7` instead of `4`), and binary/source consumers must align with the updated `Equals` NRT contract.
  - **Migration**: Update any tests asserting UUIDv4 version nibble (`4`) on `TenantId.NewId()` to expect RFC 9562 UUIDv7 (`7`), and recompile against `3.0.0`.
    ```csharp
    using EricksonLopez.MultiTenancy;

    // Before: TenantId.NewId() produced random UUIDv4
    // After: Produces monotonic RFC 9562 UUIDv7
    TenantId tenantId = TenantId.NewId();
    ```

- **BC-027: `HttpRemoteTenantStore` Enforces `RequireHttps = true`, Rejects Path-Traversal Identifiers, and Cross-Checks Returned `TenantId`**
  - **Component**: `HttpRemoteTenantStoreOptions` (`src/EricksonLopez.MultiTenancy/Stores/HttpRemoteTenantStoreOptions.cs:35-40`), `HttpRemoteTenantStore` (`src/EricksonLopez.MultiTenancy/Stores/HttpRemoteTenantStore.cs:40-160`)
  - **Previous State**: `HttpRemoteTenantStore` permitted non-loopback `http://` URIs, did not block `/`, `\`, `?`, `#`, `%`, `.`, or `..` in lookup identifiers, and accepted remote payloads without verifying `payload.Id` matched the requested `TenantId` or identifier.
  - **Current State**: `HttpRemoteTenantStoreOptions.RequireHttps` defaults to `true` (throwing `ArgumentException` on non-HTTPS non-loopback URIs), rejects traversal/delimiter characters in identifiers, and fails closed if returned `TenantInfo.Id` is empty or mismatches the requested tenant.
  - **Impact**: Non-HTTPS non-loopback remote tenant endpoints, unescaped path/query characters in identifiers, or mismatched remote responses fail closed instead of succeeding.
  - **Migration**: Configure `https://` endpoints for remote tenant catalogs (or set `options.RequireHttps = false` strictly in trusted private/test networks) and ensure remote API responses return matching `TenantInfo.Id` values.
    ```csharp
    using System;
    using EricksonLopez.MultiTenancy.Stores;

    // Before: Plain HTTP remote endpoints were accepted unconditionally
    // var opts = new HttpRemoteTenantStoreOptions { BaseAddress = new Uri("http://tenants.internal") };

    // After: Use HTTPS (or explicitly set RequireHttps = false in isolated private networks)
    var opts = new HttpRemoteTenantStoreOptions
    {
        BaseAddress = new Uri("https://tenants.internal"),
        RequireHttps = true
    };
    ```

### Added
- **Multi-Tenant Distributed Cache Package (`EricksonLopez.MultiTenancy.Caching`)**:
  - Added 16th ecosystem package providing `TenantDistributedCacheDecorator` and `AddTenantDistributedCache()` / `AddMultiTenantDistributedCache()` to partition `IDistributedCache` keys fail-closed as `t:{tenantId:N}:{key}`.
- **5-Plane Execution Topology & Validation (`Abstractions`, `Core`, `AspNetCore`, `Dapper`, `PostgreSql`)**:
  - Added `ExecutionPlane` (`Unspecified`, `Control`, `Tenant`, `M2M`, `Bootstrap`), `ExecutionPlaneExtensions`, `IMultiPlaneContext`, `IMultiPlaneContextAccessor`, `MultiPlaneContextValidator`, `MultiPlaneValidationOptions`, and `MultiPlaneErrors`.
  - Added `MultiPlaneExecutionContext`, `AmbientMultiPlaneContextAccessor`, and `AddMultiPlaneExecutionContext(...)` in `EricksonLopez.MultiTenancy`.
  - Added `MultiPlaneContextMiddleware`, `UseMultiPlaneContext()`, `[RequireExecutionPlane]`, `RequireExecutionPlaneFilter`, `IBranchScopeValidator`, and `MultiPlaneAspNetCoreOptions` in `EricksonLopez.MultiTenancy.AspNetCore`.
  - Added `MultiPlaneDapperExtensions` (`CreateMultiPlaneParameters`, `WithMultiPlaneContext`) in `EricksonLopez.MultiTenancy.Dapper`.
  - Added `PostgreSqlMultiPlaneRlsExtensions`, `UnifiedMultiPlaneRlsExtensions`, `MultiPlaneRlsWireContext`, `PostgreSqlReadOnlyRlsBatchExtensions`, and `PostgreSqlRolePrivilegeVerifier` in `EricksonLopez.MultiTenancy.PostgreSql`.
- **1:N Holding Background Job Orchestration & Feature Gating (`Abstractions`, `Core`)**:
  - Added `IMultiTenantJobExecutor`, `MultiTenantJobExecutor`, `ITenantCompanyDiscoveryService`, `TenantCompanyScope`, and `AddMultiTenantJobExecutor<TDiscovery>()` for fault-isolated per-company background execution and Control-plane orchestration.
  - Added `FeatureFlag` value object and `IFeatureGate` fail-closed feature evaluation contract.
- **SignalR Tenant & Holding Isolation (`EricksonLopez.MultiTenancy.AspNetCore`)**:
  - Added `MultiTenantSignalRHubFilter`, `SignalRTenantIsolation` deterministic group naming (`TenantGroup`, `TenantUserGroup`, `TenantCompanyGroup`, `TenantCompanyBranchGroup`, `CompanyGroup`, `CompanyBranchGroup`, `UserGroup`), and `ValidateHubCallerScope` / `ValidateHubCallerScopeAsync`.
- **Multi-Plane Testing Primitives (`EricksonLopez.MultiTenancy.Testing`)**:
  - Added `MultiPlaneContextBuilder`, `TestMultiPlaneContext`, and `MultiPlanePostgresContainerFixture`.
- **Diagnostics & Telemetry**:
  - Expanded OpenTelemetry span attributes for cross-tenant platform administration auditing.
  - Zero-allocation health check verification for tenant catalog connectivity.
- **Span Formatting & TypeConverter (`Abstractions`)**:
  - Implemented `IFormattable`, `ISpanFormattable`, `IUtf8SpanFormattable`, and `TenantIdTypeConverter` on `TenantId`, plus `UnwrapTenantTransaction` across database dialect packages and `docs/migration-v3.md`.

### Changed
- Standardized build configuration on `System.Threading.Lock`, `ReadOnlySpan<char>` alternate dictionary lookups, `LangVersion 14.0`, `AnalysisLevel 10.0-recommended`, `ImplicitUsings=disable`, and centralized `Microsoft.CodeAnalysis.PublicApiAnalyzers` tracking.
- Sanitized untrusted identifier values in `TenantErrors.InvalidId` and `TenantId` exceptions (`_maxReflectedIdentifierLength = 64`).

## [2.0.0] - 2026-09-23

### Breaking Changes

- **BC-001: `ITenantContext.RequiredTenant` Validates `Tenant.IsActive` and Throws `TenantInactiveException`**
  - **Component**: `ITenantContext.RequiredTenant` (`src/EricksonLopez.MultiTenancy.Abstractions/ITenantContext.cs:35-48`)
  - **Previous State**: `ITenantContext.RequiredTenant` only checked whether `Tenant` was non-null and returned inactive tenants without throwing.
  - **Current State**: Validates `Tenant.IsActive` and throws `TenantInactiveException` if `Tenant.IsActive` is `false`.
  - **Impact**: Callers accessing `RequiredTenant` for inactive or suspended tenants now receive `TenantInactiveException`.
  - **Migration**: Catch `TenantInactiveException` or inspect `context.Tenant?.IsActive` before accessing `RequiredTenant`.

- **BC-002: `DefaultTenantScopeFactory.CreateScope` Rejects Inactive Tenants with `TenantInactiveException`**
  - **Component**: `DefaultTenantScopeFactory.CreateScope` (`src/EricksonLopez.MultiTenancy/DefaultTenantScopeFactory.cs:30-59`)
  - **Previous State**: Created background DI scopes for any non-null `ITenantInfo` regardless of `tenant.IsActive`.
  - **Current State**: Validates `tenant.IsActive` and throws `TenantInactiveException` if `tenant.IsActive` is `false`.
  - **Impact**: Background jobs creating scopes for suspended tenants throw `TenantInactiveException`.
  - **Migration**: Ensure tenant activation before creating a tenant scope or use `IPlatformAdminContext` for administrative operations on suspended tenants.

- **BC-003: Mandatory Non-Nullable `DbTransaction` Parameter in `SqlServerSessionContextExtensions.SetTenantSessionContextAsync`**
  - **Component**: `SqlServerSessionContextExtensions.SetTenantSessionContextAsync` (`src/EricksonLopez.MultiTenancy.SqlServer/SqlServerSessionContextExtensions.cs:25-70`)
  - **Previous State**: `DbTransaction? transaction = null` was an optional 3rd parameter.
  - **Current State**: Moved `DbTransaction transaction` to the 2nd parameter position and made it mandatory and non-nullable.
  - **Impact**: Compile-time breaking change (`CS1503`) for callers omitting `transaction` or using the old parameter order.
  - **Migration**: Pass an explicit transaction via `connection.SetTenantSessionContextAsync(transaction, tenantContext)` or use `connection.BeginTenantTransactionAsync(tenantContext)`.

- **BC-004: Mandatory Non-Nullable `DbTransaction` Parameter in `MySqlTenantExtensions.SetTenantSessionVariableAsync`**
  - **Component**: `MySqlTenantExtensions.SetTenantSessionVariableAsync` (`src/EricksonLopez.MultiTenancy.MySql/MySqlTenantExtensions.cs:25-70`)
  - **Previous State**: `DbTransaction? transaction = null` was an optional 3rd parameter.
  - **Current State**: Moved `DbTransaction transaction` to the 2nd parameter position and made it mandatory.
  - **Impact**: Compile-time breaking change for callers omitting `transaction` or using the old parameter order.
  - **Migration**: Update invocations to `connection.SetTenantSessionVariableAsync(transaction, tenantContext)` or use `connection.BeginTenantTransactionAsync(tenantContext)`.

- **BC-005: Mandatory Non-Nullable `DbTransaction` Parameter in `MariaDbTenantExtensions.SetTenantSessionVariableAsync`**
  - **Component**: `MariaDbTenantExtensions.SetTenantSessionVariableAsync` (`src/EricksonLopez.MultiTenancy.MariaDb/MariaDbTenantExtensions.cs:25-70`)
  - **Previous State**: `DbTransaction? transaction = null` was an optional 3rd parameter.
  - **Current State**: Moved `DbTransaction transaction` to the 2nd parameter position and made it mandatory.
  - **Impact**: Compile-time breaking change for callers omitting `transaction` or using the old parameter order.
  - **Migration**: Update invocations to `connection.SetTenantSessionVariableAsync(transaction, tenantContext)` or use `connection.BeginTenantTransactionAsync(tenantContext)`.

- **BC-006: Mandatory Non-Nullable `DbTransaction` Parameter in `OracleVpdExtensions.SetTenantVpdContextAsync`**
  - **Component**: `OracleVpdExtensions.SetTenantVpdContextAsync` (`src/EricksonLopez.MultiTenancy.Oracle/OracleVpdExtensions.cs:25-70`)
  - **Previous State**: `DbTransaction? transaction = null` was an optional 3rd parameter.
  - **Current State**: Moved `DbTransaction transaction` to the 2nd parameter position and made it mandatory.
  - **Impact**: Compile-time breaking change for callers omitting `transaction` or using the old parameter order.
  - **Migration**: Update invocations to `connection.SetTenantVpdContextAsync(transaction, tenantContext)` or use `connection.BeginTenantTransactionAsync(tenantContext)`.

- **BC-007: `TenantResolutionMiddleware` Constructor Binary Signature Updated with `IOptions<TenantResolutionMiddlewareOptions>?`**
  - **Component**: `TenantResolutionMiddleware` (`src/EricksonLopez.MultiTenancy.AspNetCore/TenantResolutionMiddleware.cs:25-45`)
  - **Previous State**: 2-parameter constructor `.ctor(RequestDelegate, ILogger<TenantResolutionMiddleware>)`.
  - **Current State**: 3-parameter constructor adding optional `IOptions<TenantResolutionMiddlewareOptions>? options = null`.
  - **Impact**: Binary breaking change (`MissingMethodException`) for pre-compiled assemblies invoking the 2-parameter constructor without recompilation.
  - **Migration**: Recompile consuming assemblies against v2.0.0+.

- **BC-008: `HostNameTenantResolutionStrategy` Constructor Binary Signature Updated**
  - **Component**: `HostNameTenantResolutionStrategy` (`src/EricksonLopez.MultiTenancy.AspNetCore/Strategies/HostNameTenantResolutionStrategy.cs:20-45`)
  - **Previous State**: 2-parameter constructor `.ctor(IHttpContextAccessor, IServiceProvider)`.
  - **Current State**: 4-parameter constructor adding optional `IOptions<HostNameTenantResolutionStrategyOptions>?` and `ILogger<HostNameTenantResolutionStrategy>?`.
  - **Impact**: Binary breaking change (`MissingMethodException`) for pre-compiled assemblies invoking the 2-parameter constructor.
  - **Migration**: Recompile consuming assemblies against v2.0.0+.

- **BC-009: `TenantCookieAuthenticationEvents<TTenant>` Constructor Binary Signature Updated**
  - **Component**: `TenantCookieAuthenticationEvents<TTenant>` (`src/EricksonLopez.MultiTenancy.Authentication/TenantCookieAuthenticationEvents.cs:20-40`)
  - **Previous State**: 1-parameter constructor `.ctor(string tenantClaimType = "tenant_id")`.
  - **Current State**: 2-parameter constructor adding optional `bool requireTenantClaim = true`.
  - **Impact**: Binary breaking change (`MissingMethodException`) for pre-compiled assemblies invoking the 1-parameter constructor.
  - **Migration**: Recompile consuming assemblies against v2.0.0+.

- **BC-010: Fail-Closed Store Miss Behavior (`FailOnStoreMiss = true`) in `TenantResolutionMiddleware`**
  - **Component**: `TenantResolutionMiddleware` (`src/EricksonLopez.MultiTenancy.AspNetCore/TenantResolutionMiddleware.cs:80-140`)
  - **Previous State**: Unrecognized tenant IDs resolved by a strategy passed through the middleware when not found in `ITenantStore`.
  - **Current State**: Enforces `FailOnStoreMiss = true` by default, terminating requests for unknown tenants with HTTP 404 Not Found.
  - **Impact**: Requests carrying a tenant ID that does not exist in `ITenantStore` now receive HTTP 404 instead of proceeding with an unresolved context.
  - **Migration**: Set `FailOnStoreMiss = false` in `TenantResolutionMiddlewareOptions` or decorate endpoints with `[AllowAnonymousTenant]` if passthrough is required.

- **BC-011: Authenticated Principal Tenant Claim Validation (`ValidateAuthenticatedPrincipalTenantClaim = true`) in `TenantResolutionMiddleware`**
  - **Component**: `TenantResolutionMiddleware` (`src/EricksonLopez.MultiTenancy.AspNetCore/TenantResolutionMiddleware.cs:140-195`)
  - **Previous State**: Middleware did not cross-check the authenticated `ClaimsPrincipal`'s `tenant_id` claim against tenants resolved from headers or routes.
  - **Current State**: Validates authenticated principal tenant claims by default (`ValidateAuthenticatedPrincipalTenantClaim = true`), returning HTTP 403 Forbidden on claim mismatch or untrusted header resolution.
  - **Impact**: Authenticated requests with mismatched `tenant_id` claims or missing claims combined with untrusted header resolution are rejected with HTTP 403.
  - **Migration**: Include matching `tenant_id` claims in authenticated principals or set `ValidateAuthenticatedPrincipalTenantClaim = false`.

- **BC-012: `TenantCookieAuthenticationEvents<TTenant>` Rejects Cookie Principals Missing Tenant Claims (`requireTenantClaim = true`)**
  - **Component**: `TenantCookieAuthenticationEvents<TTenant>` (`src/EricksonLopez.MultiTenancy.Authentication/TenantCookieAuthenticationEvents.cs:40-69`)
  - **Previous State**: Cookie principals lacking a `tenant_id` claim were accepted even when an active tenant context was present.
  - **Current State**: Rejects cookie principals missing the tenant claim by default (`requireTenantClaim = true`) when an active tenant context exists.
  - **Impact**: Cookie sessions without a `tenant_id` claim are rejected during principal validation.
  - **Migration**: Emit the `tenant_id` claim when issuing authentication cookies or pass `requireTenantClaim: false`.

- **BC-013: Expanded Roslyn Analyzers `ELMT001` and `ELMT002` to `TenantId`, `TenantInfo`, `ITenantInfo`, and Background Workers**
  - **Component**: `EricksonLopez.MultiTenancy.Analyzers` (`StaticTenantContextAnalyzer.cs`, `CaptiveTenantDependencyAnalyzer.cs`)
  - **Previous State**: `ELMT001` and `ELMT002` only checked `ITenantContext` fields in standard singleton services.
  - **Current State**: Enforces static and captive-dependency rules across `TenantId`, `TenantInfo`, and `ITenantInfo` fields and properties, including `IHostedService`, `BackgroundService`, and `Worker` classes.
  - **Impact**: Projects with `TreatWarningsAsErrors=true` storing tenant types in static fields or singleton/worker properties will fail compilation.
  - **Migration**: Resolve tenant state per operation using `ITenantScopeFactory`.

- **BC-014: Regex Identifier Validation on `PostgreSqlRlsExtensions.SetTenantRlsContextAsync`**
  - **Component**: `PostgreSqlRlsExtensions.SetTenantRlsContextAsync` (`src/EricksonLopez.MultiTenancy.PostgreSql/PostgreSqlRlsExtensions.cs:35-85`)
  - **Previous State**: Custom `sessionVariable` names were interpolated without regex validation.
  - **Current State**: Validates `sessionVariable` against `^[a-zA-Z0-9_.]+$`, throwing `ArgumentException` on invalid characters.
  - **Impact**: Passing session variable names containing spaces, quotes, or semicolons throws `ArgumentException`.
  - **Migration**: Use valid PostgreSQL custom GUC variable names matching `^[a-zA-Z0-9_.]+$` (e.g., `"app.current_tenant"`).

- **BC-015: Path Traversal Validation on `{Name}` Template in `SqliteTenantConnectionFactory.GetConnectionString`**
  - **Component**: `SqliteTenantConnectionFactory.GetConnectionString` (`src/EricksonLopez.MultiTenancy.Sqlite/SqliteTenantConnectionFactory.cs:30-75`)
  - **Previous State**: Interpolated `tenant.Name` into `{Name}` connection string templates without checking for path traversal characters.
  - **Current State**: Validates `tenant.Name` against `..`, `/`, `\`, and invalid filename characters when `{Name}` is used, throwing `ArgumentException`.
  - **Impact**: Tenant names containing slashes or `..` throw `ArgumentException` when resolving SQLite connection strings via `{Name}`.
  - **Migration**: Use alphanumeric/hyphenated tenant names or use `{TenantId}` in SQLite connection string templates.

- **BC-016: Automatic Scoped `TTenant` Registration in `AddMultiTenancy<TTenant>()` Throws `TenantNotFoundException` When Unresolved**
  - **Component**: `ServiceCollectionExtensions.AddMultiTenancy<TTenant>` (`src/EricksonLopez.MultiTenancy/ServiceCollectionExtensions.cs:25-75`)
  - **Previous State**: `TTenant` was not registered directly in DI; services injected `ITenantContext<TTenant>`.
  - **Current State**: Registers `TTenant` as a scoped service resolving `sp.GetRequiredService<ITenantContext<TTenant>>().RequiredTenant`, which throws `TenantNotFoundException` if no tenant is resolved.
  - **Impact**: Resolving `TTenant` directly in a scope with no active tenant throws `TenantNotFoundException`.
  - **Migration**: Inject `ITenantContext<TTenant>` and check `.HasTenant` when optional tenant resolution is expected.

- **BC-017: `TenantResolutionMiddleware` Throws `TenantResolutionConflictException` Instead of `InvalidOperationException` on Strategy Conflict**
  - **Component**: `TenantResolutionMiddleware` (`src/EricksonLopez.MultiTenancy.AspNetCore/TenantResolutionMiddleware.cs:95-135`), `TenantResolutionConflictException`
  - **Previous State**: Threw a generic `InvalidOperationException` when multiple strategies resolved conflicting tenant IDs.
  - **Current State**: Throws strongly-typed `TenantResolutionConflictException` (inheriting `InvalidOperationException`) or writes HTTP 409 Problem Details when `WriteProblemDetailsOnConflict = true`.
  - **Impact**: Code checking exact exception type `ex.GetType() == typeof(InvalidOperationException)` will observe `TenantResolutionConflictException`.
  - **Migration**: Catch `TenantResolutionConflictException` (or `InvalidOperationException` via inheritance).

### Added
- **Multi-tier Hierarchy Abstractions (`EricksonLopez.MultiTenancy.Abstractions`)**:
  - `IOrganizationContext`: Unified composite interface combining `ITenantContext`, `ICompanyContext`, and `IBranchContext`.
  - `ICompanyContext`: Legal entity context abstraction exposing `CompanyId` and `HasCompanyContext`.
  - `IBranchContext`: Branch/facility context abstraction exposing `BranchId`, `AllowedBranchIds`, and `AllBranchesAllowed`.
  - `IPlatformAdminContext`: Elevated cross-tenant platform administration contract exposing `IsPlatformAdmin` and `AuditReason` (ADR-004).
  - `ISpanParsable<TenantId>` interface implementation and zero-allocation parsing overloads: `TenantId.Create(ReadOnlySpan<char>)`, `TenantId.From(ReadOnlySpan<char>)`, `TenantId.Parse(ReadOnlySpan<char>, IFormatProvider?)`, `TenantId.TryParse(ReadOnlySpan<char>, IFormatProvider?, out TenantId)`.
  - Asynchronous tenant streaming support on `ITenantStore` and `ITenantStore<TTenant>` via default interface method `GetAllStreamAsync(CancellationToken)`.
  - `TenantResolutionSource.Source` default property on `ITenantResolutionStrategy`.
- **Core Implementation (`EricksonLopez.MultiTenancy`)**:
  - `PlatformAdminContext`: Immutable record implementation of `IPlatformAdminContext` with `PlatformAdminContext.None` singleton.
  - `AmbientTenantContextHolder`: Ambient context holder managing `AsyncLocal<ITenantContext>` propagation for background jobs, message queues, and non-HTTP workers without HttpContext dependencies.
  - Automatic scoped `TTenant` registration in `services.AddMultiTenancy<TTenant>()` for direct injection of typed tenant models into domain services.
  - Striped locking (64 stripes via `SemaphoreSlim`) and negative lookup caching in `CachedTenantStore<TTenant>`.
  - Optional `maxCapacity` bounded limit constructor in `InMemoryTenantStore<TTenant>`.
- **ASP.NET Core Integration (`EricksonLopez.MultiTenancy.AspNetCore`)**:
  - `InternalGatewayHeaderTenantResolutionStrategy`: Header-based resolution strategy validating a shared gateway secret header to prevent tenant spoofing behind reverse proxies.
  - `AllowAnonymousTenantAttribute` and `IAllowAnonymousTenantMetadata`: Endpoint metadata attribute allowing requests with missing or unregistered tenant identifiers to proceed past `TenantResolutionMiddleware`.
  - `TenantResolutionConflictException`: Strongly-typed exception thrown when conflicting tenant resolution strategies evaluate disparate tenant identifiers, exposing `FirstTenantId`, `FirstStrategy`, `SecondTenantId`, and `SecondStrategy`.
  - `TenantResolutionMiddlewareOptions`: Configuration options controlling `FailOnStoreMiss`, `WriteProblemDetailsOnConflict`, `IncludeStrategyDetailsInConflictResponse`, `ValidateAuthenticatedPrincipalTenantClaim`, and `TenantClaimType`.
  - `HostNameTenantResolutionStrategyOptions`: Configuration options controlling hostname extraction, root domains, port stripping, and custom subdomain patterns.
  - `TenantOptionsCacheOptions`: Configuration options controlling per-tenant options caching behavior.
- **Per-Tenant Authentication (`EricksonLopez.MultiTenancy.Authentication`)**:
  - `services.AddPerTenantAuthentication<TTenant>(Action<TenantAuthenticationOptions>)`: Fluent registration for dynamic per-tenant authentication schemes and cookie configurations.
- **Relational Database Session Reset & Invariants**:
  - `EricksonLopez.MultiTenancy.SqlServer`: Synchronous session context reset via `ResetTenantSessionContext(connection, transaction, sessionKey)` and strongly-typed `SqlConnection` overloads.
  - `EricksonLopez.MultiTenancy.MySql`: Synchronous session variable reset via `ResetTenantSessionVariable(connection, transaction, variableName)`.
  - `EricksonLopez.MultiTenancy.MariaDb`: Synchronous session variable reset via `ResetTenantSessionVariable(connection, transaction, variableName)`.
  - `EricksonLopez.MultiTenancy.Oracle`: Synchronous VPD identifier clear via `ResetTenantVpdContext(connection, transaction)`.
  - `EricksonLopez.MultiTenancy.PostgreSql`: Strongly-typed `NpgsqlConnection` extension overloads for `BeginTenantTransactionAsync` and `SetTenantRlsContextAsync`, and diagnostic helper `PostgreSqlRlsDiagnostics`.
- **Dapper & Organization Extensions (`EricksonLopez.MultiTenancy.Dapper`)**:
  - Multi-tier Dapper parameter helpers: `CreateOrganizationParameters(IOrganizationContext)` and `WithOrganization(DynamicParameters, IOrganizationContext)`.
- **Roslyn Analyzers (`EricksonLopez.MultiTenancy.Analyzers`)**:
  - `ELMT004`: Analyzer detecting database superuser credentials (`postgres`, `sa`, `root`) in connection strings that bypass Row-Level Security.
  - Code fix provider `TenantContextStaticFieldCodeFixProvider` for `ELMT001`.

---

## [1.0.0] - 2026-08-27

### Added
- **Core Abstractions (`EricksonLopez.MultiTenancy.Abstractions`)**:
  - Strongly-typed `TenantId` readonly record struct backed by `Guid` with deterministic parsing, comparison, and `System.Text.Json` converter.
  - Core interfaces: `ITenantInfo`, `ITenantContext`, `ITenantContext<TTenant>`, `ITenantResolver`, `ITenantResolutionStrategy`, `ITenantStore`, `ITenantLookupStore`, `ITenantScope`, `ITenantScopeFactory`, `ITenantEntity`.
  - Domain errors and exceptions: `TenantErrors`, `TenantNotFoundException`, `TenantInactiveException`.
  - `TenantResolutionSource` audit enumeration.
- **Core Implementation (`EricksonLopez.MultiTenancy`)**:
  - `ScopedTenantContextAccessor` ensuring request-scoped write-once tenant context without ambient `AsyncLocal` context leakage.
  - `DefaultTenantScopeFactory` for creating isolated DI scopes for non-HTTP background jobs and message handlers.
  - In-memory tenant store (`InMemoryTenantStore<TTenant>`) for development and testing.
  - Caching decorator (`CachedTenantStore<TTenant>`) using `IMemoryCache` with expiration policies.
  - Upstream remote HTTP tenant store (`HttpRemoteTenantStore<TTenant>`).
  - Multi-tenancy health check integration (`MultiTenancyHealthCheck`).
- **Roslyn Analyzers (`EricksonLopez.MultiTenancy.Analyzers`)**:
  - `ELMT001`: Static tenant context field analyzer.
  - `ELMT002`: Captive tenant context in singleton service analyzer.
  - `ELMT003`: Dapper execution without tenant parameter analyzer.
- **ASP.NET Core Integration (`EricksonLopez.MultiTenancy.AspNetCore`)**:
  - `TenantResolutionMiddleware` orchestrating resolution strategies with fail-closed conflict detection (ADR-008).
  - Built-in resolution strategies: `ClaimTenantResolutionStrategy`, `HostNameTenantResolutionStrategy`, `RouteTenantResolutionStrategy`, `BasePathTenantResolutionStrategy`, `HeaderTenantResolutionStrategy`, `StaticTenantResolutionStrategy`, `DelegateTenantResolutionStrategy`.
  - Minimal API endpoint filter (`RequireTenantFilter`) and `.RequireTenant()` extension.
  - Per-tenant options cache (`TenantOptionsCache<TOptions, TTenant>`).
- **Per-Tenant Authentication (`EricksonLopez.MultiTenancy.Authentication`)**:
  - Dynamic per-tenant authentication scheme selection and `TenantCookieAuthenticationEvents<TTenant>`.
- **Configuration Store (`EricksonLopez.MultiTenancy.Configuration`)**:
  - `ConfigurationTenantStore<TTenant>` binding tenant metadata from `IConfiguration` and `IOptionsMonitor`.
- **Dapper Integration (`EricksonLopez.MultiTenancy.Dapper`)**:
  - Parameter helpers: `WithTenant(DynamicParameters, ITenantContext)` and `CreateTenantParameters(ITenantContext)`.
- **Database Dialect Integrations**:
  - `EricksonLopez.MultiTenancy.PostgreSql`: PostgreSQL Row Level Security (RLS) enforcement via transaction-scoped `SET LOCAL` (`BeginTenantTransactionAsync`, `SetTenantRlsContextAsync`) and catalog store `PostgreSqlTenantStore`.
  - `EricksonLopez.MultiTenancy.SqlServer`: SQL Server `SESSION_CONTEXT` management via `sp_set_session_context` and `sp_set_session_context @reset`.
  - `EricksonLopez.MultiTenancy.MySql`: MySQL session variable isolation (`@app_tenant_id`).
  - `EricksonLopez.MultiTenancy.MariaDb`: MariaDB session variable isolation (`@app_tenant_id`).
  - `EricksonLopez.MultiTenancy.Oracle`: Oracle Virtual Private Database (VPD) and `DBMS_SESSION.SET_IDENTIFIER`.
  - `EricksonLopez.MultiTenancy.Sqlite`: SQLite database-per-tenant (`ISqliteTenantConnectionFactory`) and temp table session context.
- **OpenTelemetry & Observability (`EricksonLopez.MultiTenancy.OpenTelemetry`)**:
  - Distributed tracing via `TenantActivitySource`, W3C Baggage propagation, metrics via `TenantMetrics`, and trace enrichment.
- **Testing Kit (`EricksonLopez.MultiTenancy.Testing`)**:
  - Test doubles: `FakeTenantStore`, `FakeTenantResolutionStrategy`, `TestTenantContext`, `TenantContextBuilder`, and `FakeDbInfrastructure`.
- **Executable Showcase (`EricksonLopez.MultiTenancy.Showcase`)**:
  - 12-level progressive reference application covering conceptual foundations, configuration, Dapper, RLS, background jobs, conflict detection, scalability, custom stores, OpenTelemetry, enterprise architecture, and comprehensive public API coverage (Levels 00 to 11).
- **DevOps & Quality Gates**:
  - Full CI/CD pipelines with Stryker mutation testing (100% test coverage, >95% mutation score threshold), SonarCloud static analysis, Sigstore provenance attestation, and NuGet OIDC publishing.

### Breaking Changes

- **BC-101: Strongly-Typed Immutable `TenantId` Readonly Record Struct**
  - **Component**: `TenantId` (`EricksonLopez.MultiTenancy.Abstractions`)
  - **Previous State**: Tenant identifiers were represented as raw mutable `string` values across contracts.
  - **Current State**: Re-architected `TenantId` as an immutable `readonly record struct` backed by `Guid`.
  - **Impact**: Code accepting or returning raw `string` tenant identifiers fails compilation (`CS1503`).
  - **Migration**: Parse identifiers using `TenantId.Create(string)`, `TenantId.From(string)`, or `TenantId.TryCreate(string, out TenantId)`.

- **BC-102: Replaced `AsyncLocalTenantContextAccessor` with DI-Scoped `ScopedTenantContextAccessor`**
  - **Component**: `ScopedTenantContextAccessor` (`EricksonLopez.MultiTenancy`)
  - **Previous State**: Registered `AsyncLocalTenantContextAccessor` as `Singleton`.
  - **Current State**: Registers `ScopedTenantContextAccessor` as `Scoped` via `AddMultiTenancy()`.
  - **Impact**: Manual `AddSingleton<ITenantContextAccessor>` registrations fail or bypass request-scoped write-once isolation.
  - **Migration**: Remove manual `ITenantContextAccessor` registrations and register multi-tenancy via `services.AddMultiTenancy()`.

- **BC-103: Fail-Closed Tenant Resolution Conflict Detection (`ADR-008`)**
  - **Component**: `TenantResolutionMiddleware` (`EricksonLopez.MultiTenancy.AspNetCore`)
  - **Previous State**: Conflicting tenant identifiers resolved across multiple strategies overwrote earlier values silently.
  - **Current State**: Aborts requests immediately when two or more strategies resolve distinct tenant identifiers within the same HTTP request.
  - **Impact**: Requests supplying conflicting tenant identifiers across headers, routes, or claims fail instead of accepting last-write-wins resolution.
  - **Migration**: Align strategy ordering and client request metadata so all active strategies agree on a single tenant identifier.

- **BC-104: JWT Claims Precedence Over Client-Controlled HTTP Headers (`ADR-003`)**
  - **Component**: `ClaimTenantResolutionStrategy`, `TenantResolutionMiddleware` (`EricksonLopez.MultiTenancy.AspNetCore`)
  - **Previous State**: Client-controlled HTTP headers or route parameters could override authenticated JWT claims.
  - **Current State**: Authenticated `ClaimTenantResolutionStrategy` results take strict precedence and reject discrepant client headers.
  - **Impact**: Authenticated requests carrying mismatched `X-Tenant-Id` headers are rejected.
  - **Migration**: Omit discrepant tenant headers on authenticated requests or ensure header values match the authenticated JWT `tenant_id` claim.

- **BC-105: Mandatory Transaction-Scoped `SET LOCAL` for PostgreSQL RLS (`ADR-009`)**
  - **Component**: `PostgreSqlRlsExtensions.BeginTenantTransactionAsync` (`EricksonLopez.MultiTenancy.PostgreSql`)
  - **Previous State**: Allowed session-level `SET` statements outside an explicit database transaction.
  - **Current State**: Mandates transaction-scoped `SET LOCAL` via `BeginTenantTransactionAsync` to prevent connection pool context leakage.
  - **Impact**: Setting PostgreSQL RLS context without an active ADO.NET transaction is rejected.
  - **Migration**: Open a tenant-scoped transaction via `await connection.BeginTenantTransactionAsync(tenantContext)` prior to executing RLS-protected queries.

- **BC-106: Removal of `EricksonLopez.MultiTenancy.EntityFrameworkCore` Package (`ADR-001`)**
  - **Component**: `EricksonLopez.MultiTenancy.EntityFrameworkCore`
  - **Previous State**: Provided EF Core `MultiTenantDbContext` and runtime-reflected global query filters.
  - **Current State**: Removed package completely to enforce zero-reflection Native AOT safety and database-level RLS.
  - **Impact**: Projects referencing `EricksonLopez.MultiTenancy.EntityFrameworkCore` fail package restore and compilation.
  - **Migration**: Remove `<PackageReference Include="EricksonLopez.MultiTenancy.EntityFrameworkCore" />` and migrate persistence to Dapper + database-level RLS (`EricksonLopez.MultiTenancy.PostgreSql`).

- **BC-107: Removal of Implicit SQL String Rewriting and Global Filter Injection (`ADR-005`, `ADR-007`)**
  - **Component**: `EricksonLopez.MultiTenancy.Dapper`
  - **Previous State**: Supported implicit SQL string rewriting for tenant predicates.
  - **Current State**: Enforces explicit `WHERE tenant_id = @TenantId` parameterization (`WithTenant`) combined with database RLS policies.
  - **Impact**: Queries relying on automatic SQL string mutation will no longer have predicates injected implicitly.
  - **Migration**: Pass explicit `@TenantId` parameters via `DynamicParameters.WithTenant(tenantContext)` and enable database RLS policies.

- **BC-108: Explicit Target Framework Alignment in `v1.0.0`**
  - **Component**: `Directory.Build.props`
  - **Previous State**: Pre-release builds included preview `net10.0` target framework monikers.
  - **Current State**: Scoped `v1.0.0` target frameworks to `net8.0;net9.0`.
  - **Impact**: Projects targeting `net10.0` against `v1.0.0` bound to the `net9.0` asset via forward compatibility.
  - **Migration**: Upgrade to `v3.0.0` for native `net10.0` build assets.

[Unreleased]: https://github.com/ericksonlopezf/dotnet-multitenancy/compare/v3.0.0...HEAD
[3.0.0]: https://github.com/ericksonlopezf/dotnet-multitenancy/compare/v2.0.0...v3.0.0
[2.0.0]: https://github.com/ericksonlopezf/dotnet-multitenancy/compare/v1.0.0...v2.0.0
[1.0.0]: https://github.com/ericksonlopezf/dotnet-multitenancy/releases/tag/v1.0.0

