# ADR-012: Observability & OpenTelemetry Tenant Enrichment

## Status
Accepted

## Date
2026-09-04 (Synchronized for `v3.0.0`)

## Context
In distributed multi-tenant systems, traces and metrics must correlate tenant activity so operators can diagnose per-tenant latency, resolution failures, and noisy-neighbor behavior without introducing:
1. **Sensitive Data & Secret Leakage:** Leaking connection strings, credentials, or arbitrary tenant property dictionaries into telemetry backends.
2. **Metric Cardinality Explosion:** Emitting unbounded `tenant.id` or `tenant.name` labels onto Prometheus / OpenTelemetry metric time series.
3. **Outbound Third-Party Baggage Exfiltration (`THR-16`):** Automatically injecting W3C `baggage: tenant.id=...` onto `Activity.Current`, which .NET's `SocketsHttpHandler` / `DiagnosticsHandler` forwards on *all* outbound `HttpClient` requests — including external third-party SaaS webhooks and APIs.

## Decision
In `EricksonLopez.MultiTenancy.OpenTelemetry` (`ActivitySource` and `Meter` named `"EricksonLopez.MultiTenancy"`), we enforce the following telemetry contracts:

1. **Standardized Span Attributes (`TenantActivitySource.Tags` / `TenantActivityTags`):**
   - `EnrichWithTenant(this Activity?, ITenantContext?)` and `ITenantTraceEnricher.Enrich(ITenantContext)` tag active `Activity` spans with bounded attributes:
     - `tenant.id` (`TenantId.ToString()`)
     - `tenant.name` (`ITenantInfo.Name` — *Note `THR-15`: in B2C systems where tenant names contain personal names/emails, use pseudonymous slugs for `ITenantInfo.Name`*)
     - `tenant.source` (`TenantResolutionSource` name)
     - `tenant.is_active` (`bool`)
   - `RecordTenantResolutionFailure(this Activity?, Error, string? strategyName)` records an `ActivityEvent` named `"tenant.resolution_failed"` with `"error.type"`, `"error.message"`, and optional `"tenant.resolution_strategy"`.
   - `ITenantInfo.ConnectionString` and `ITenantInfo.Properties` are **never** written to spans or baggage.

2. **Strictly Opt-In W3C Baggage (`SetTenantBaggage`):**
   - `EnrichWithTenant` does **not** mutate W3C Baggage automatically.
   - Propagating `"tenant.id"` via W3C Baggage requires an explicit opt-in call to `activity.SetTenantBaggage(tenantId)`.
   - **Security Boundary (`THR-16` & `INV-13`):** Call `SetTenantBaggage` only when all downstream `HttpClient` calls remain within trusted internal microservice boundaries (or strip `baggage` headers on outbound third-party `HttpClient` pipelines). Furthermore, incoming W3C `baggage` headers are **never** trusted or read as a tenant resolution strategy.

3. **Low-Cardinality Metrics (`TenantMetrics`):**
   - Exposes four instruments on `Meter("EricksonLopez.MultiTenancy")`:
     - `tenant.resolution.total` (`Counter<long>`)
     - `tenant.resolution.failures` (`Counter<long>`)
     - `tenant.resolution.conflicts` (`Counter<long>`)
     - `tenant.resolution.duration` (`Histogram<double>`, unit `ms`)
   - Metric helper methods (`RecordResolutionSuccess`, `RecordResolutionFailure`, `RecordResolutionConflict`) attach strictly bounded, low-cardinality tags (`tenant.strategy`, `tenant.source`, `status`, `error.code`, `tenant.strategy.first`, `tenant.strategy.second`) and **never** attach `tenant.id` or `tenant.name`.

## Consequences
### Positive
- Safe distributed tracing correlation without metric cardinality explosion.
- Zero accidental exfiltration of `ConnectionString`, `Properties`, or unapproved outbound W3C `Baggage`.

### Negative
- Applications must explicitly invoke `ITenantTraceEnricher.Enrich` / `EnrichWithTenant`, `TenantMetrics.RecordResolution*`, and (where desired internally) `SetTenantBaggage`.
