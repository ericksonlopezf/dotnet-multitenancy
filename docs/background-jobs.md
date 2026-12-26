# Background Processing & Multi-Company Job Scoping — EricksonLopez.MultiTenancy

> **Status:** Active (`v3.0.0`)  
> **Target Frameworks:** `net10.0`

---

## 1. The Challenge of Non-HTTP Workloads

Significant enterprise SaaS workloads run outside an HTTP `HttpContext`:
- Long-lived hosted workers (`IHostedService`, `BackgroundService`).
- Message broker consumers (RabbitMQ, Azure Service Bus, Amazon SQS, Kafka).
- Scheduled batch jobs and 1:N holding company reconciliations (Hangfire, Quartz.NET, cron timers).

Because no incoming HTTP pipeline runs `TenantResolutionMiddleware`, background jobs must construct explicit, isolated Dependency Injection (`IServiceScope`) and ambient execution scopes per unit of work — never sharing a single scope across multiple tenants or companies.

---

## 2. Architecture: `ITenantScopeFactory` & `IMultiTenantJobExecutor`

`EricksonLopez.MultiTenancy` provides two complementary primitives for background execution:

1. **`ITenantScopeFactory` (`DefaultTenantScopeFactory`):** Creates a dedicated `ITenantScope` (`IAsyncDisposable` + `IDisposable`) for a resolved `ITenantInfo`, pre-populating both `ScopedTenantContextAccessor` (`ITenantContext`) and lexical `AmbientTenantContextHolder.Current`.
2. **`IMultiTenantJobExecutor` (`MultiTenantJobExecutor`):** Discovers active `(TenantId, CompanyId)` pairs (`TenantCompanyScope`) in `ExecutionPlane.Control` via `ITenantCompanyDiscoveryService`, then executes each company iteration inside its own `AsyncServiceScope` and `ExecutionPlane.Tenant` (`IsBackgroundExecution = true`) scope with per-company fault isolation.

```mermaid
flowchart TD
    Job["Background Consumer / Cron Worker"] -->|"1. GetTenantAsync(tenantId, ct)"| Store["ITenantStore"]
    Store -->|"2. Result<ITenantInfo> (check IsSuccess & IsActive)"| Job
    Job -->|"3. CreateScope(tenantResult.Value, BackgroundJob)"| Factory["ITenantScopeFactory"]
    Factory -->|"4. Spawn Isolated DI & Lexical Scope"| Scope["ITenantScope\n(Scoped ITenantContext Bound)"]
    Scope -->|"5. Resolve Scoped Services & Execute"| Service["Scoped Repositories / Handlers"]
    Service -->|"6. await using DisposeAsync()"| Done["Deterministic Teardown"]
```

---

## 3. Implementation Patterns

### Pattern A: Single-Tenant Queue Consumer (`Result<ITenantInfo>` + `ITenantScopeFactory`)

`ITenantStore.GetTenantAsync` returns `Result<ITenantInfo>` (from `EricksonLopez.Result`). Always verify `tenantResult.IsSuccess` and `tenantResult.Value.IsActive` before opening the scope. Pass `TenantResolutionSource.BackgroundJob` when you want explicit background audit attribution (note that `CreateScope(ITenantInfo, TenantResolutionSource)` defaults `source` to `TenantResolutionSource.ExplicitScope` when omitted):

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public sealed class OrderSubmittedConsumer
{
    private readonly ITenantStore _tenantStore;
    private readonly ITenantScopeFactory _scopeFactory;

    public OrderSubmittedConsumer(ITenantStore tenantStore, ITenantScopeFactory scopeFactory)
    {
        _tenantStore = tenantStore;
        _scopeFactory = scopeFactory;
    }

    public async Task ConsumeAsync(OrderSubmittedMessage message, CancellationToken ct)
    {
        // 1. Fetch Result<ITenantInfo> from store and verify active state
        var tenantResult = await _tenantStore.GetTenantAsync(message.TenantId, ct);
        if (!tenantResult.IsSuccess || !tenantResult.Value.IsActive)
        {
            throw new InvalidOperationException(
                $"Tenant '{message.TenantId}' could not be resolved or is inactive.");
        }

        // 2. Open an isolated DI scope (defaults to ExplicitScope; pass BackgroundJob for audit tagging)
        await using var scope = _scopeFactory.CreateScope(
            tenantResult.Value,
            TenantResolutionSource.BackgroundJob);

        // 3. Resolve scoped dependencies inside the isolated tenant scope
        var orderService = scope.ServiceProvider.GetRequiredService<IOrderProcessingService>();
        await orderService.ProcessOrderAsync(message.OrderId, ct);
    }
}
```

---

### Pattern B: Multi-Tenant Scheduled Loop (`BackgroundService` + `GetAllStreamAsync`)

> [!IMPORTANT]
> **Batch Isolation Invariant:** When iterating across multiple tenants, you **MUST** create and dispose a fresh `ITenantScope` inside the loop body for every single tenant. Never reuse one `IServiceScope` across two tenants, and never inject `ITenantContext` directly into the `BackgroundService` constructor (`ELMT002`).

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

public sealed class DailyInvoiceGenerationService : BackgroundService
{
    private readonly ITenantStore _tenantStore;
    private readonly ITenantScopeFactory _scopeFactory;
    private readonly ILogger<DailyInvoiceGenerationService> _logger;

    public DailyInvoiceGenerationService(
        ITenantStore tenantStore,
        ITenantScopeFactory scopeFactory,
        ILogger<DailyInvoiceGenerationService> logger)
    {
        _tenantStore = tenantStore;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await foreach (var tenant in _tenantStore.GetAllStreamAsync(stoppingToken))
            {
                if (!tenant.IsActive)
                {
                    continue;
                }

                try
                {
                    await using var scope = _scopeFactory.CreateScope(
                        tenant,
                        TenantResolutionSource.BackgroundJob);

                    var billingProcessor = scope.ServiceProvider.GetRequiredService<IBillingProcessor>();
                    await billingProcessor.GeneratePendingInvoicesAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to process invoices for tenant {TenantId}", tenant.Id);
                }
            }

            await Task.Delay(TimeSpan.FromHours(24), stoppingToken);
        }
    }
}
```

---

### Pattern C: 1:N Holding Multi-Company Orchestration (`MultiTenantJobExecutor`)

For 1:N holding architectures where a single job must discover active `(TenantId, CompanyId)` targets in `ExecutionPlane.Control` and then process each company in an isolated `ExecutionPlane.Tenant` (`IsBackgroundExecution = true`) scope with automatic per-company fault isolation:

```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Jobs;
using Microsoft.Extensions.DependencyInjection;

// 1. Register in Program.cs:
builder.Services.AddMultiTenancy();
builder.Services.AddMultiTenantJobExecutor<CatalogCompanyDiscoveryService>();

// 2. Execute fault-isolated per-company work:
var executor = app.Services.GetRequiredService<IMultiTenantJobExecutor>();
int succeededCount = await executor.ForEachActiveCompanyAsync(
    jobName: "nightly-ledger-close",
    action: async (TenantCompanyScope target, IServiceProvider scopedProvider, CancellationToken ct) =>
    {
        var planeContext = scopedProvider.GetRequiredService<IMultiPlaneContext>();
        // planeContext.Plane == ExecutionPlane.Tenant
        // planeContext.TenantId == target.TenantId
        // planeContext.CompanyId == target.CompanyId
        // planeContext.IsBackgroundExecution == true
        var ledger = scopedProvider.GetRequiredService<ICompanyLedgerService>();
        await ledger.ClosePeriodAsync(ct);
    },
    cancellationToken: stoppingToken);

// 3. Implement ITenantCompanyDiscoveryService (executed automatically in ExecutionPlane.Control)
public sealed class CatalogCompanyDiscoveryService : ITenantCompanyDiscoveryService
{
    public Task<IReadOnlyList<TenantCompanyScope>> GetActiveCompaniesAsync(CancellationToken ct = default)
    {
        IReadOnlyList<TenantCompanyScope> targets =
        [
            new TenantCompanyScope(
                TenantId.Create("11111111-1111-1111-1111-111111111111"),
                Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"))
        ];
        return Task.FromResult(targets);
    }
}
```

---

## 4. Key Lifecycle Invariants

1. **Explicit Default Resolution Source:** `ITenantScopeFactory.CreateScope(ITenantInfo tenant, TenantResolutionSource source = TenantResolutionSource.ExplicitScope)` defaults `ITenantContext.Source` to `TenantResolutionSource.ExplicitScope`; pass `TenantResolutionSource.BackgroundJob` when tagging scheduled or queue-driven background scopes.
2. **Fail-Closed Inactive Guard (`BC-002`):** Calling `CreateScope` with an inactive tenant (`!tenant.IsActive`) immediately throws `TenantInactiveException`.
3. **Immutable Scope Binding:** `ScopedTenantContextAccessor` inside `ITenantScope` is write-once and cannot be overwritten mid-job.
4. **Deterministic Async Disposal:** `ITenantScope` implements both `IAsyncDisposable` and `IDisposable`; always prefer `await using` so `IAsyncDisposable`-only scoped services (such as `DbConnection`s) dispose cleanly while restoring outer lexical context.
