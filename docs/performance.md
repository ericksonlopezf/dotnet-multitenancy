# Performance Guide & Native AOT Compatibility — EricksonLopez.MultiTenancy

This guide details the hot-path allocation discipline, Native AOT (`PublishAot=true`) compatibility boundaries across all 16 packages, and high-throughput caching strategies in `EricksonLopez.MultiTenancy` (`v3.0.0`).

---

## 1. Zero-Allocation & Low-Allocation Hot-Path Design

### `readonly record struct TenantId`
- Backed by a 128-bit `Guid` (`16` bytes on the stack; emits monotonic UUIDv7 via `TenantId.NewId()` using `Guid.CreateVersion7()`).
- Implements `IEquatable<TenantId>`, `IComparable<TenantId>`, `IParsable<TenantId>`, and `ISpanParsable<TenantId>` to eliminate boxing during dictionary lookups, comparisons, and span parsing.
- Non-throwing `TenantId.TryCreate(ReadOnlySpan<char>, out var tenantId)` avoids exception stack-trace allocations on untrusted HTTP headers, routes, and hostnames.

### Atomic Write-Once `ScopedTenantContextAccessor`
- Uses a single lock-free `Interlocked.CompareExchange` reference slot per DI scope — zero dictionary lookups, zero `lock` monitor contention, and zero torn reads.

---

## 2. Honest Native AOT & Trimming Matrix (`ADR-011`)

Across the **16 packages** in `EricksonLopez.MultiTenancy`:

- **13 of 15 Runtime Packages Enforce `<IsAotCompatible>true</IsAotCompatible>` & `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>`:**
  `Abstractions`, `EricksonLopez.MultiTenancy` (Core), `AspNetCore`, `Authentication`, `Caching`, `Configuration`, `Dapper`¹, `PostgreSql`, `MySql`, `MariaDb`, `Sqlite`, `OpenTelemetry`, and `Testing`.
- **2 Runtime Dialect Packages Explicitly Set `<IsAotCompatible>false</IsAotCompatible>`:**
  - `EricksonLopez.MultiTenancy.SqlServer` — blocked upstream by reflection/dynamic code inside `Microsoft.Data.SqlClient`.
  - `EricksonLopez.MultiTenancy.Oracle` — blocked upstream by reflection inside `Oracle.ManagedDataAccess.Core`.
- **1 Compile-Time Roslyn Package (`EricksonLopez.MultiTenancy.Analyzers`):**
  Targets `netstandard2.0` as a build-time `DevelopmentDependency` (`ELMT001`–`ELMT004`) and is never included in runtime binaries.

### Native AOT Engineering Rules for Consumers
1. **Dapper Query Materialization (`Dapper.AOT`)¹:** All parameter builders in `EricksonLopez.MultiTenancy.Dapper` (`CreateTenantParameters`, `WithTenant`, `WithOrganization`, `CreateMultiPlaneParameters`) are 100% reflection-free. However, because vanilla `Dapper` (`SqlMapper.QueryAsync<T>`) uses `System.Reflection.Emit.DynamicMethod` to materialize rows and anonymous parameter objects, applications publishing with `PublishAot=true` must pair Dapper queries with **`Dapper.AOT`** or explicit `DbDataReader` mappers (such as `ExecuteMultiPlaneReadOnlyBatchAsync` in `PostgreSql`).
2. **Source-Generated JSON Contexts:** When using `HttpRemoteTenantStore<TTenant>` with custom tenant records under `PublishAot=true`, register a compile-time `JsonSerializerContext` (`JsonTypeInfo<TTenant>`).
3. **Explicit Typed DI Registrations:** All resolution strategies, stores, and decorators use explicit typed registration factories without runtime assembly scanning.

---

## 3. High-Throughput Caching Strategies

### 1. Catalog Lookup Caching (`CachedTenantStore<TTenant>`)
Eliminate repeated database or HTTP catalog lookups during request resolution by decorating your store with `CachedTenantStore<TTenant>` (backed by `IMemoryCache` with 64-stripe `SemaphoreSlim` stampede coalescing and optional negative lookup caching):

```csharp
using System;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Stores;

builder.Services.AddMemoryCache();
builder.Services.AddPostgreSqlTenantStore<TenantInfo>(connectionString);
builder.Services.AddCachedTenantStore<TenantInfo>(options =>
{
    options.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15);
    options.SlidingExpiration = TimeSpan.FromMinutes(5);
});
```

> [!IMPORTANT]
> **TTL & Deactivation Window:** `CachedTenantStore<TTenant>` retains resolved entries until their configured TTL expires. Keep TTLs bounded (e.g., 1–15 minutes) so tenant suspension (`IsActive = false`) propagates promptly across instances (`ADR-D02`).

### 2. Application Data Distributed Caching (`EricksonLopez.MultiTenancy.Caching`)
Partition Redis, Valkey, SQL, or in-memory `IDistributedCache` entries per tenant automatically without risking cross-tenant key collisions:

```csharp
builder.Services.AddStackExchangeRedisCache(options =>
{
    options.Configuration = builder.Configuration.GetConnectionString("Redis");
});

// Decorates IDistributedCache as Scoped, prepending "t:{tenantId:N}:" fail-closed
builder.Services.AddTenantDistributedCache();
```
