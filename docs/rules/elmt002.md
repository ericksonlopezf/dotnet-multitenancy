# ELMT002: Do Not Capture Scoped Tenant Context in Singletons or Hosted Workers

| Property | Value |
|---|---|
| **Rule ID** | `ELMT002` |
| **Category** | `MultiTenancy.Safety` |
| **Severity** | `Warning` |
| **Enabled by Default** | `true` |
| **CodeFix Available** | `false` (Architectural lifecycle refactor) |
| **Applies to** | DI singleton registrations (`AddSingleton`, `TryAddSingleton`, `AddKeyedSingleton`, `ServiceDescriptor.Singleton`), `IHostedService` / `BackgroundService` implementations, and types ending in `Singleton`, `Cache`, `MemoryStore`, `HostedService`, `BackgroundService`, or `Worker` (fields, properties, constructors, and C# 12 primary constructors) |

---

## Rule Description

Services registered with **`Singleton`** lifetime or running as long-lived hosted workers (`IHostedService`, `BackgroundService`) live for the entire duration of the application host.

Capturing a scoped tenant abstraction (`ITenantContext`, `ITenantContext<T>`, `ITenantContextAccessor`, `IMultiPlaneContext`, `ICompanyContext`, `IBranchContext`, `IOrganizationContext`) inside a Singleton or Background Worker — whether via explicit fields, properties, traditional constructors, **C# 12 primary constructors**, or DI factory lambdas (`services.AddSingleton(sp => new MyService(sp.GetRequiredService<ITenantContext>()))`) — creates a **Captive Dependency**:
- Under `ValidateScopes = true` (ASP.NET Core Development), resolving the service crashes immediately with `InvalidOperationException`.
- Under `ValidateScopes = false`, the singleton permanently freezes a single scope's tenant context across all tenants for the lifetime of the process.

*(Note: Injecting singleton-safe services such as `ITenantScopeFactory`, `IMultiTenantJobExecutor`, `ITenantStore<TTenant>`, or holding `ConcurrentDictionary<TenantId, T>` inside a global cache is valid and compliant.)*

---

## Violation Examples

```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// Violation ELMT002: C# 12 primary constructor on a Cache/Singleton captures scoped ITenantContext
public sealed class TenantProductCache(ITenantContext tenantContext)
{
    public TenantId CapturedTenantId => tenantContext.RequiredTenant.Id;
}

// Violation ELMT002: BackgroundService capturing scoped IOrganizationContext
public sealed class OutboxDispatcher : BackgroundService
{
    private readonly IOrganizationContext _orgContext;

    public OutboxDispatcher(IOrganizationContext orgContext)
    {
        _orgContext = orgContext;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}

// Violation ELMT002: Explicit DI Singleton registration of a service depending on ITenantContext
// services.AddSingleton<OrderAuditService>();
// services.TryAddSingleton<IOrderAuditService, OrderAuditService>();
```

---

## Compliant Examples

### Option A: Pass `TenantId` Explicitly Into Singleton Caches (or Use `AddTenantDistributedCache()`)

```csharp
using System.Collections.Concurrent;
using EricksonLopez.MultiTenancy;

public sealed class GlobalProductCache
{
    private readonly ConcurrentDictionary<(TenantId TenantId, string ProductId), Product> _cache = new();

    public Product? GetProduct(TenantId tenantId, string productId) =>
        _cache.TryGetValue((tenantId, productId), out var product) ? product : null;

    public void SetProduct(TenantId tenantId, string productId, Product product) =>
        _cache[(tenantId, productId)] = product;
}
```

### Option B: Use `ITenantScopeFactory` (or `IMultiTenantJobExecutor`) in `BackgroundService` Workers

```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

public sealed class OutboxDispatcher(
    ITenantStore tenantStore,
    ITenantScopeFactory scopeFactory) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var tenant in tenantStore.GetAllStreamAsync(stoppingToken))
        {
            if (!tenant.IsActive) continue;

            await using var scope = scopeFactory.CreateScope(tenant, TenantResolutionSource.BackgroundJob);
            var scopedContext = scope.ServiceProvider.GetRequiredService<ITenantContext>();
            TenantId activeId = scopedContext.RequiredTenant.Id;
            // Process tenant outbox safely inside isolated scope...
        }
    }
}
```

---

## Remediation Strategy

1. Change the service registration from `AddSingleton` / `TryAddSingleton` to **`AddScoped`** if the service is per-request.
2. For global caches, pass `TenantId` (`_tenantContext.RequiredTenant.Id`) at the method call boundary or decorate `IDistributedCache` with `services.AddTenantDistributedCache()` (`EricksonLopez.MultiTenancy.Caching`).
3. For `BackgroundService` / `IHostedService` workers, inject `ITenantScopeFactory` or `IMultiTenantJobExecutor` and create a fresh scope per tenant/company iteration.
