# Showcase Level 03: Real-World Domain Scenarios & Dapper Parameterization

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level03_RealWorldUseCases/RealWorldUseCasesDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level03_RealWorldUseCases/RealWorldUseCasesDemo.cs)  
> **Packages Covered:** `EricksonLopez.MultiTenancy.Dapper`, `EricksonLopez.MultiTenancy.AspNetCore`, `EricksonLopez.MultiTenancy.Authentication`

---

## 1. Overview

Level 03 demonstrates a real-world invoicing domain service pairing Minimal API route groups (`.RequireTenant()`), `IInvoiceRepository` backed by `CreateTenantParameters()` (and inline `new CommandDefinition(...)` for `ELMT003` compliance), 5-Plane/1:N holding parameter helpers (`MultiPlaneDapperExtensions`), and `TenantCookieAuthenticationEvents<TenantInfo>`.

---

## 2. Compiled Showcase Walkthrough (`RealWorldUseCasesDemo.cs`)

```csharp
using System;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Authentication;
using EricksonLopez.MultiTenancy.Dapper;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Testing;

var acme = SeedTenants.CreateAcme();
var tenantCtx = TenantContext.Create(acme, TenantResolutionSource.JwtClaim);
using var fakeConn = new FakeDbConnection();
var repo = new InvoiceRepository(fakeConn, tenantCtx);

var invoice = new Invoice
{
    TenantId = acme.Id,
    InvoiceNumber = "INV-2026-0001",
    Amount = 499.95m,
    Status = "Issued"
};
_ = await repo.CreateAsync(invoice, ct);
_ = await repo.GetByIdAsync(invoice.Id, ct);

// Multi-plane & 1:N holding Dapper parameters
var mpContext = new MultiPlaneContextBuilder()
    .AsHoldingCompanyPlane(acme.Id, Guid.NewGuid(), branchId: Guid.NewGuid(), userId: Guid.NewGuid())
    .Build();

var companyParams = mpContext.CreateCompanyParameters();
var requiredCompanyBag = new DynamicParameters().WithRequiredCompany(mpContext);
var multiPlaneParams = mpContext.CreateMultiPlaneParameters(requireCompany: true);
var explicitMultiPlaneBag = new DynamicParameters().WithMultiPlaneContext(mpContext, requireCompany: true);
```

---

## 3. Navigation

- **Previous Level:** [Level 02 — Full Configuration & Strategies](level-02-resolution-strategies.md)
- **Next Level:** [Level 04 — Advanced Pipelines, Dialects & Analyzers](level-04-shared-database-rls.md)
