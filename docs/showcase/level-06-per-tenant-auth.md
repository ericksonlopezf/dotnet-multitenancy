# Showcase Level 06: Fault Models, Conflict Detection & Feature Gates

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level06_ErrorHandling/ErrorHandlingDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level06_ErrorHandling/ErrorHandlingDemo.cs)  
> **Packages Covered:** `EricksonLopez.MultiTenancy.Abstractions`, `EricksonLopez.MultiTenancy`, `EricksonLopez.MultiTenancy.AspNetCore`, `EricksonLopez.MultiTenancy.Testing`

---

## 1. Overview

Level 06 verifies fail-closed security and domain failure semantics:
1. **ADR-008 Strategy Conflict Detection:** Non-short-circuiting strategy evaluation throws `TenantResolutionConflictException` when JWT claim and header disagree.
2. **Inactive & Unresolved Guards:** `TenantErrors.Inactive`, `TenantInactiveException`, `TenantContext.Empty`, and `TenantNotFoundException`.
3. **5-Plane Context Validator (`MultiPlaneContextValidator`) & `MultiPlaneErrors`:** Validates `ExecutionPlane` boundaries and returns `MultiPlane.PlaneForbidden` on cross-plane calls.
4. **Fail-Closed Feature Gating (`IFeatureGate` & `FeatureFlag`):** Non-throwing `IsEnabledAsync` and `EnsureEnabledAsync` returning `Result` errors when disabled.

---

## 2. Compiled Showcase Walkthrough (`ErrorHandlingDemo.cs`)

```csharp
using System;
using System.Collections.Generic;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.Features;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Testing;

// 1. ADR-008 conflict detection
var strat1 = new FakeTenantResolutionStrategy(SeedTenants.AcmeId, "JwtClaims");
var strat2 = new FakeTenantResolutionStrategy(SeedTenants.GlobexId, "Header");
// Invoking TenantResolutionMiddleware.InvokeAsync throws TenantResolutionConflictException

// 2. 5-Plane validation invariants
var valOpts = new MultiPlaneValidationOptions
{
    RequireCompanyInTenantPlane = true,
    RequireCompanyInM2MPlane = true,
    RequireBackgroundForBootstrapPlane = true
};
var validHolding = MultiPlaneExecutionContext.ForHoldingCompany(SeedTenants.AcmeId, Guid.NewGuid(), Guid.NewGuid());
var okResult = MultiPlaneContextValidator.Validate(validHolding, valOpts);

var controlCtx = MultiPlaneExecutionContext.ForControlPlane(Guid.NewGuid());
var forbiddenResult = MultiPlaneContextValidator.ValidateRequiredPlane(controlCtx, ExecutionPlane.Tenant, valOpts);
// forbiddenResult.Error.Code == "MultiPlane.PlaneForbidden"
```

---

## 3. Navigation

- **Previous Level:** [Level 05 — Execution Mechanics & 1:N Holding Jobs](level-05-aspnetcore-integration.md)
- **Next Level:** [Level 07 — Scalability, DB-per-Tenant & Caching](level-07-native-aot-and-performance.md)
