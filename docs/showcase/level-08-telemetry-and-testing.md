# Showcase Level 08: Custom Extensibility & Seam Replacement

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level08_Customization/CustomizationDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level08_Customization/CustomizationDemo.cs)  
> **Packages Covered:** `EricksonLopez.MultiTenancy.Abstractions`, `EricksonLopez.MultiTenancy`, `EricksonLopez.MultiTenancy.AspNetCore`

---

## 1. Overview

Level 08 implements every extensibility interface natively without modifying library source:
- **`CustomEnterpriseTenant : ITenantInfo`** typed model registered with `services.AddMultiTenancy<CustomEnterpriseTenant>()`.
- **`CustomApiKeyTenantResolutionStrategy : ITenantResolutionStrategy`** validating a custom protocol token.
- **`CustomEnterpriseTenantStore : ITenantLookupStore<CustomEnterpriseTenant>`** supporting typed and untyped streaming/lookups.
- **`CustomBranchScopeValidator : IBranchScopeValidator`** authorizing branch pins inside 1:N holding architectures.

---

## 2. Compiled Showcase Walkthrough (`CustomizationDemo.cs`)

```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

public record CustomEnterpriseTenant : ITenantInfo
{
    public TenantId Id { get; init; } = TenantId.NewId();
    public string Name { get; init; } = string.Empty;
    public string? ConnectionString { get; init; }
    public bool IsActive { get; init; } = true;
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();
    public string SubscriptionPlan { get; init; } = "EnterprisePlus";
    public int MaxConcurrentConnections { get; init; } = 500;
}

public sealed class CustomBranchScopeValidator(HashSet<Guid> authorizedBranches) : IBranchScopeValidator
{
    public ValueTask<bool> IsBranchAuthorizedAsync(
        TenantId tenantId, Guid? companyId, Guid branchId, CancellationToken ct = default) =>
        ValueTask.FromResult(!tenantId.IsEmpty && companyId.HasValue && authorizedBranches.Contains(branchId));
}
```

---

## 3. Navigation

- **Previous Level:** [Level 07 — Scalability, DB-per-Tenant & Caching](level-07-native-aot-and-performance.md)
- **Next Level:** [Level 09 — Observability & Health Checks](level-09-observability.md)
