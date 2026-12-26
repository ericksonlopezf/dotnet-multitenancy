# Showcase Level 09: OpenTelemetry Observability & Health Checks

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level09_Observability/ObservabilityDemo.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level09_Observability/ObservabilityDemo.cs)  
> **Packages Covered:** `EricksonLopez.MultiTenancy`, `EricksonLopez.MultiTenancy.OpenTelemetry`

---

## 1. Overview

Level 09 wires telemetry and subsystem health checks:
- **Distributed Tracing (`TenantActivitySource`, `TenantActivityExtensions`, `ITenantTraceEnricher`):** Enriches `Activity` spans with semantic tags and opt-in `SetTenantBaggage`.
- **Resolution Metrics (`TenantMetrics`):** Records resolution successes, failures, duration histograms, and ADR-008 conflict counters.
- **Health Checks (`MultiTenancyHealthCheck`, `MultiTenancyHealthCheckExtensions`):** Verifies store availability via `AddMultiTenancyHealthCheck()` and `CreateHealthCheckRegistration()`.

---

## 2. Compiled Showcase Walkthrough (`ObservabilityDemo.cs`)

```csharp
using System.Diagnostics;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.HealthChecks;
using EricksonLopez.MultiTenancy.OpenTelemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

services.AddMultiTenancyOpenTelemetry();
services.AddMultiTenancyHealthCheck(options =>
{
    options.FailureStatus = HealthStatus.Degraded;
    options.IncludeDiagnosticData = true;
    options.StoreProbe = async (store, ct) => (await store.GetTenantAsync(SeedTenants.AcmeId, ct)).IsSuccess;
});

using var activity = TenantActivitySource.Source.StartActivity("ProcessTenantOrder");
if (activity is not null)
{
    activity.EnrichWithTenant(tenantContext);
    activity.SetTenantBaggage(tenantContext.RequiredTenant.Id);
    TenantMetrics.RecordResolutionSuccess("ClaimTenantResolutionStrategy", tenantContext.Source, 1.45);
}

var registration = MultiTenancyHealthCheckExtensions.CreateHealthCheckRegistration("multitenancy-showcase");
```

---

## 3. Navigation

- **Previous Level:** [Level 08 — Custom Extensibility & Seam Replacement](level-08-telemetry-and-testing.md)
- **Next Level:** [Level 10 — Enterprise Architecture & Testing Harnesses](level-10-enterprise-architecture.md)
