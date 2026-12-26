# Showcase Level 07: High-Throughput, DB-per-Tenant & Distributed Caching

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level07_Scalability/ScalabilityDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level07_Scalability/ScalabilityDemo.cs)  
> **Packages Covered:** `EricksonLopez.MultiTenancy`, `EricksonLopez.MultiTenancy.Caching`, `EricksonLopez.MultiTenancy.Sqlite`

---

## 1. Overview

Level 07 exercises scalability patterns across storage and caching:
1. **Database-per-Tenant (`SqliteTenantConnectionFactory`):** Safe `{TenantId}_{Name}.db` template interpolation (`connectionString: null` on template-routed `TenantInfo`) with automatic directory provisioning and deterministic cleanup.
2. **In-Memory Catalog Cache (`CachedTenantStore<TTenant>`):** Absolute/sliding expirations, negative caching, and deterministic invalidation (`Invalidate`, `InvalidateByIdentifier`).
3. **Fail-Closed Distributed Cache (`TenantDistributedCacheDecorator`):** Automatic `t:{tenantId:N}:{key}` key prefixing over `IDistributedCache` (`SetAsync`, `GetAsync`, `RefreshAsync`, `RemoveAsync`).

---

## 2. Compiled Showcase Walkthrough (`ScalabilityDemo.cs`)

```csharp
using System;
using System.IO;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Caching;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Sqlite;
using EricksonLopez.MultiTenancy.Stores;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;

// 1. SQLite physical DB-per-tenant factory
var template = $"Data Source={Path.Combine(tempDir, "{TenantId}_{Name}.db")};Pooling=False";
ISqliteTenantConnectionFactory factory = new SqliteTenantConnectionFactory(template);
var acme = new TenantInfo(SeedTenants.AcmeId, "acme-corp", connectionString: null, isActive: true);
string acmeConnStr = factory.BuildConnectionString(acme);

// 2. CachedTenantStore invalidation
cachedStore.Invalidate(SeedTenants.AcmeId);
cachedStore.InvalidateByIdentifier(acme.Name);

// 3. DistributedCache key partitioning (t:{tenantId:N}:catalog:featured)
services.AddDistributedMemoryCache();
services.AddMultiTenancy();
services.AddTenantDistributedCache();
await cache.SetAsync("catalog:featured", [0x10, 0x20], entryOpts, ct);
_ = await cache.GetAsync("catalog:featured", ct);
await cache.RefreshAsync("catalog:featured", ct);
await cache.RemoveAsync("catalog:featured", ct);
```

---

## 3. Navigation

- **Previous Level:** [Level 06 — Fault Models & Error Handling](level-06-per-tenant-auth.md)
- **Next Level:** [Level 08 — Custom Extensibility & Seam Replacement](level-08-telemetry-and-testing.md)
