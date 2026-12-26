# Showcase Level 10: Enterprise Reference Architecture & Testing Harnesses

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level10_EnterpriseArchitecture/EnterpriseArchitectureDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level10_EnterpriseArchitecture/EnterpriseArchitectureDemo.cs)  
> **Packages Covered:** `Abstractions`, `Core`, `Dapper`, `OpenTelemetry`, `Testing`

---

## 1. Overview

Level 10 composes Clean Architecture services with official test builders and least-privilege fixtures from `EricksonLopez.MultiTenancy.Testing`:
1. **`OrderProcessingService`:** Clean domain/application service consuming `IInvoiceRepository`, `ITenantContext`, and `ITenantTraceEnricher`.
2. **`TenantContextBuilder` & `TestTenantContext`:** Fluent builders and resettable doubles without DI containers.
3. **`MultiPlaneContextBuilder` & `TestMultiPlaneContext`:** Fluent 5-Plane test double covering `Control`, `Tenant`, `HoldingCompany`, `M2M`, `Bootstrap`, and `Unauthenticated` contexts with lexical `BeginScope`.
4. **`MultiPlanePostgresContainerFixture`:** Provisions `NOSUPERUSER NOBYPASSRLS` PostgreSQL runtime roles (`BuildLeastPrivilegeRoleBootstrapSql`, `BuildRuntimeConnectionString`, `ProvisionLeastPrivilegeRoleAsync`).

---

## 2. Compiled Showcase Walkthrough (`EnterpriseArchitectureDemo.cs`)

```csharp
using System;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Testing;

var holdingBuilt = new MultiPlaneContextBuilder()
    .AsHoldingCompanyPlane(SeedTenants.AcmeId, Guid.NewGuid(), Guid.NewGuid())
    .Build();

using (holdingBuilt.BeginScope(holdingBuilt))
{
    _ = holdingBuilt.Current.Plane; // ExecutionPlane.Tenant
}

// Provision non-superuser runtime credentials for real FORCE ROW LEVEL SECURITY integration suites
string bootstrapSql = MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql(
    "app_user", "DemoRuntimePass!2026", ["public"]);
string runtimeConnStr = MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString(
    "Host=localhost;Database=enterprise;Username=migration_owner;Password=OwnerPass!2026",
    "app_user",
    "DemoRuntimePass!2026");
```

---

## 3. Navigation

- **Previous Level:** [Level 09 — Observability & Health Checks](level-09-observability.md)
- **Next Level:** [Level 11 — Comprehensive Public API Coverage Gate](level-11-comprehensive-api-coverage.md)
