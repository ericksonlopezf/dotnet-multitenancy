# Showcase Level 02: Full Configuration, Strategies & AOT Stores

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level02_FullConfiguration/FullConfigurationDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level02_FullConfiguration/FullConfigurationDemo.cs)  
> **Packages Covered:** `EricksonLopez.MultiTenancy`, `EricksonLopez.MultiTenancy.AspNetCore`, `EricksonLopez.MultiTenancy.Authentication`, `EricksonLopez.MultiTenancy.Configuration`

---

## 1. Overview

Level 02 configures every resolution strategy (`Claim`, `InternalGatewayHeader` with ephemeral runtime secret via `RandomNumberGenerator`, `HostName`, `Route`, `BasePath`, `Static`, `Delegate`), all 4 `AddPerTenantOptions` overloads, both `AddPerTenantAuthentication` overloads, `AddConfigurationTenantStore<TenantInfo>`, `AddCachedTenantStore<TenantInfo>`, and Native AOT `AddHttpRemoteTenantStore<TenantInfo>(ShowcaseJsonContext.Default.TenantInfo, ...)`.

---

## 2. Compiled Showcase Walkthrough (`FullConfigurationDemo.cs`)

```csharp
using System;
using System.Security.Cryptography;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Authentication;
using EricksonLopez.MultiTenancy.Configuration;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

services.AddMultiTenancy();
services.AddAspNetCoreMultiTenancy(options =>
{
    options.FailOnStoreMiss = true;
    options.WriteProblemDetailsOnConflict = true;
    options.RejectInactiveTenants = true;
    options.TenantClaimType = "tenant_id";
});

// Ephemeral cryptographic gateway secret (never hardcode production secrets)
var ephemeralGatewaySecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
services.AddInternalHeaderTenantResolution(ephemeralGatewaySecret);

services.AddHostNameTenantStrategy(opts =>
{
    opts.BaseDomain = "platform.example.com";
    opts.ExcludedSubdomains.Add("www");
});
services.AddRouteTenantStrategy("tenantId");
services.AddBasePathStrategy(segmentIndex: 0);

// Per-tenant options + cookie isolation + configuration + cache + AOT HTTP store
services.AddPerTenantOptions<SampleTenantSettings, TenantInfo>(
    cache => cache.MaxCapacity = 1000,
    (settings, tenant) => settings.MaxUsers = 500);

services.AddPerTenantAuthentication<TenantInfo>(authOpts =>
{
    authOpts.IsolateCookieNamesPerTenant = true;
});

services.AddMemoryCache();
services.AddCachedTenantStore<TenantInfo>();
services.AddHttpRemoteTenantStore<TenantInfo>(
    ShowcaseJsonContext.Default.TenantInfo,
    options =>
    {
        options.BaseAddress = new Uri("https://tenant-service.internal");
        options.RequireHttps = true;
    });
```

---

## 3. Navigation

- **Previous Level:** [Level 01 — Quick Start & Registration](level-01-getting-started.md)
- **Next Level:** [Level 03 — Real-World Domain Scenarios](level-03-database-per-tenant.md)
