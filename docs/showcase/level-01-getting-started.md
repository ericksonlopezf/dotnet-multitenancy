# Showcase Level 01: Quick Start & Service Registration

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level01_QuickStart/QuickStartDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level01_QuickStart/QuickStartDemo.cs)  
> **Packages Covered:** `EricksonLopez.MultiTenancy`, `EricksonLopez.MultiTenancy.AspNetCore`

---

## 1. Overview

Level 01 configures minimal multi-tenancy with `AddMultiTenancy()`, `AddAspNetCoreMultiTenancy()`, `AddInMemoryTenantStore<TenantInfo>()`, and endpoint binding of `ITenantContext`. Notice `SeedTenants.CreateAcme()` uses static factory methods rather than `static` properties to satisfy Roslyn rule `ELMT001`.

---

## 2. Compiled Showcase Walkthrough (`QuickStartDemo.cs`)

```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

public static void ConfigureServices(IServiceCollection services)
{
    services.AddMultiTenancy();
    services.AddAspNetCoreMultiTenancy();

    services.AddInMemoryTenantStore<TenantInfo>(store =>
    {
        store.AddOrUpdate(SeedTenants.CreateAcme());
        store.AddOrUpdate(SeedTenants.CreateGlobex());
    });
}

public static void ConfigureApp(WebApplication app)
{
    app.MapGet("/api/quickstart/current-tenant", (ITenantContext tenantContext) =>
    {
        if (!tenantContext.IsResolved)
        {
            return Results.Ok(new { Status = "Unresolved" });
        }

        var tenant = tenantContext.RequiredTenant;
        return Results.Ok(new
        {
            Status = "Resolved",
            TenantId = tenant.Id.ToString(),
            TenantName = tenant.Name,
            ResolutionSource = tenantContext.Source.ToString(),
            IsActive = tenant.IsActive
        });
    });
}
```

---

## 3. Navigation

- **Previous Level:** [Level 00 — Conceptual Foundations](level-00-introduction.md)
- **Next Level:** [Level 02 — Full Configuration & Strategies](level-02-resolution-strategies.md)
