# Showcase Level 05: Execution Mechanics, Lexical Scopes & 1:N Holding Jobs

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level05_BackgroundProcessing/BackgroundProcessingDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level05_BackgroundProcessing/BackgroundProcessingDemo.cs)  
> **Packages Covered:** `EricksonLopez.MultiTenancy.Abstractions`, `EricksonLopez.MultiTenancy`

---

## 1. Overview

Level 05 demonstrates non-HTTP background execution:
- **`ITenantScopeFactory` (`DefaultTenantScopeFactory`):** Isolates DI container lifetimes per background tenant job.
- **`AmbientTenantContextHolder` & `AmbientMultiPlaneContextAccessor`:** Parent-linked lexical `ScopeNode` async stacks restoring nested scopes deterministically on `Dispose`.
- **`IMultiTenantJobExecutor` (`MultiTenantJobExecutor`):** Enumerates active `(TenantId, CompanyId)` scopes via `ITenantCompanyDiscoveryService` inside `Control` plane discovery and executes each holding company inside its own isolated `Tenant` plane DI scope.

---

## 2. Compiled Showcase Walkthrough (`BackgroundProcessingDemo.cs`)

```csharp
using System;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Jobs;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

var planeAccessor = new AmbientMultiPlaneContextAccessor();
var controlCtx = MultiPlaneExecutionContext.ForControlPlane(operatorUserId: Guid.NewGuid(), isBackgroundExecution: true);
var holdingCtx = MultiPlaneExecutionContext.ForHoldingCompany(SeedTenants.AcmeId, Guid.NewGuid());

using (planeAccessor.BeginScope(controlCtx))
{
    using (planeAccessor.BeginScope(holdingCtx))
    {
        // ExecutionPlane.Tenant active here
    }
    // Deterministically restored to ExecutionPlane.Control
}

// 1:N Holding job execution across active (TenantId, CompanyId) pairs
services.AddMultiTenantJobExecutor<ShowcaseCompanyDiscoveryService>();
var jobExecutor = sp.GetRequiredService<IMultiTenantJobExecutor>();
int executedCompanies = await jobExecutor.ForEachActiveCompanyAsync(
    "ShowcaseInvoiceSync",
    (scopeKey, scopedProvider, token) => Task.CompletedTask,
    ct);
```

---

## 3. Navigation

- **Previous Level:** [Level 04 — Advanced Pipelines, Dialects & Analyzers](level-04-shared-database-rls.md)
- **Next Level:** [Level 06 — Fault Models & Error Handling](level-06-per-tenant-auth.md)
