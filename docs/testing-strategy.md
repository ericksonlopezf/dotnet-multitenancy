# Testing Strategy & Quality Gates — EricksonLopez.MultiTenancy

This document describes the testing philosophy, quality metrics, 19-project test suite composition, and Stryker.NET mutation testing gate mechanics for `EricksonLopez.MultiTenancy` (`v3.0.0`).

> For CI/CD pipeline architecture and workflow automation, see [ci-cd-and-quality.md](ci-cd-and-quality.md).

---

## 1. Quality Objectives & Target Metrics

The `EricksonLopez.MultiTenancy` testing strategy ensures that every architectural invariant, fail-closed security boundary, 5-Plane transition, and public API across all **16 production packages** (`net10.0` + `netstandard2.0`) is verified deterministically across **19 test projects**.

| Metric | Target | Current Status | Gate Enforcement |
| :--- | :---: | :---: | :---: |
| **Line Coverage** | **100.00%** | **100.00%** (16/16 packages) | Required before PR merge |
| **Branch Coverage** | **100.00%** | **100.00%** (16/16 packages) | Required before PR merge |
| **Method Coverage** | **100.00%** | **100.00%** (16/16 packages) | Required before PR merge |
| **Mutation Score (Stryker)** | **>= 95.00%** | **96.47%** (`6,045 / 6,266`; `high: 100`, `low: 98`, `break: 95`) | Verified in `publish.yml` & `mutation-testing.yml` |
| **Native AOT Smoke Test** | **100% Pass** | **100% Pass** (`AotSmokeTest`) | Verified in `aot-smoke-test.yml` |

---

## 2. Package Quality Tracking Matrix (19 Test Projects)

| Component | Type | Line Cov | Branch Cov | Method Cov | Stryker Score | Status |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: |
| `EricksonLopez.MultiTenancy.Abstractions` | Contracts, `TenantId` & 5-Plane Model | 100.00% | 100.00% | 100.00% | 98.49% | **PASSED** |
| `EricksonLopez.MultiTenancy` (Core) | Core Engine, Scopes & Job Executor | 100.00% | 100.00% | 100.00% | 96.61% | **PASSED** |
| `EricksonLopez.MultiTenancy.Analyzers` | Roslyn Analyzers (`ELMT001`–`ELMT004`) | 100.00% | 100.00% | 100.00% | 96.21% | **PASSED** |
| `EricksonLopez.MultiTenancy.AspNetCore` | HTTP Ingress, Multi-Plane & SignalR | 100.00% | 100.00% | 100.00% | 95.19% | **PASSED** |
| `EricksonLopez.MultiTenancy.Authentication` | Per-Tenant Auth & Cookie Events | 100.00% | 100.00% | 100.00% | 96.95% | **PASSED** |
| `EricksonLopez.MultiTenancy.Caching` | `IDistributedCache` Tenant Decorator | 100.00% | 100.00% | 100.00% | 100.00% | **PASSED** |
| `EricksonLopez.MultiTenancy.Configuration` | `IConfiguration` Tenant Store | 100.00% | 100.00% | 100.00% | 96.97% | **PASSED** |
| `EricksonLopez.MultiTenancy.Dapper` | Explicit Parameter Builders | 100.00% | 100.00% | 100.00% | 98.61% | **PASSED** |
| `EricksonLopez.MultiTenancy.OpenTelemetry` | Distributed Tracing & Metrics | 100.00% | 100.00% | 100.00% | 100.00% | **PASSED** |
| `EricksonLopez.MultiTenancy.PostgreSql` | PostgreSQL `SET LOCAL` RLS & Store | 100.00% | 100.00% | 100.00% | 95.24% | **PASSED** |
| `EricksonLopez.MultiTenancy.SqlServer` | SQL Server `SESSION_CONTEXT` | 100.00% | 100.00% | 100.00% | 97.25% | **PASSED** |
| `EricksonLopez.MultiTenancy.MySql` | MySQL Session Variables | 100.00% | 100.00% | 100.00% | 97.62% | **PASSED** |
| `EricksonLopez.MultiTenancy.MariaDb` | MariaDB Session Variables | 100.00% | 100.00% | 100.00% | 97.62% | **PASSED** |
| `EricksonLopez.MultiTenancy.Oracle` | Oracle VPD (`DBMS_SESSION`) | 100.00% | 100.00% | 100.00% | 95.77% | **PASSED** |
| `EricksonLopez.MultiTenancy.Sqlite` | SQLite DB-Per-Tenant & Temp Table | 100.00% | 100.00% | 100.00% | 95.70% | **PASSED** |
| `EricksonLopez.MultiTenancy.Testing` | Test Doubles & ADO.NET Fakes | 100.00% | 100.00% | 100.00% | 97.30% | **PASSED** |
| `EricksonLopez.MultiTenancy.ArchitectureTests` | ArchUnitNET & BCL `System.Reflection` Boundaries | N/A | N/A | N/A | N/A | **PASSED** |
| `EricksonLopez.MultiTenancy.AotSmokeTest` | Native AOT (`PublishAot=true`) Smoke Test | N/A | N/A | N/A | N/A | **PASSED** |
| `EricksonLopez.MultiTenancy.IntegrationTests` | Live Testcontainers (6 SQL Engines + Redis) | N/A | N/A | N/A | N/A | **PASSED** |

---

## 3. Test Suites & Architecture Rules

### 3.1 Unit & Adversarial Security Tests (16 Package Test Projects)

Each of the 16 `src/` packages has a dedicated `tests/EricksonLopez.MultiTenancy.*.Tests` xUnit project verifying:
- `TenantId` parsing, equality, comparisons, and `System.Text.Json` serialization.
- 5-Plane (`Unspecified`, `Control`, `Tenant`, `M2M`, `Bootstrap`) and 1:N Holding (`Tenant -> Company -> Branch`) anti-contamination rules.
- HTTP resolution precedence, ADR-008 fail-closed conflict detection (`409 Conflict` / `TenantResolutionConflictException`), principal anti-spoofing, and SignalR scope isolation.
- Atomic write-once `ScopedTenantContextAccessor`, out-of-order lexical scope disposal safety, and `MultiTenantJobExecutor` per-company fault isolation.
- `TenantDistributedCacheDecorator` key prefixing (`t:{tenantId:N}:{key}`) and fail-closed unresolved/inactive tenant rejection.
- Store lookups, 64-stripe `CachedTenantStore` stampede protection, and database transaction-wrapper socket severing on session-reset failure.

### 3.2 Architecture & Boundary Tests (`ArchitectureTests`)

- Verified with **ArchUnitNET** and **BCL `System.Reflection`**.
- Enforces zero dependency leakage from `Abstractions` to database SDKs or ASP.NET Core.
- Ensures `ITenantContextAccessor` cannot be registered as a Singleton.
- Verifies that the 6 SQL dialect packages do not reference ASP.NET Core or `EricksonLopez.MultiTenancy.Dapper`.

### 3.3 Roslyn Analyzer & CodeFix Verification (`Analyzers.Tests`)

Uses `Microsoft.CodeAnalysis.CSharp.Workspaces` to verify diagnostics and code fixes across all four rules:
- `ELMT001`: Static tenant/multi-plane context field & property detection + `static` removal CodeFix.
- `ELMT002`: Captive tenant context in `Singleton` registrations, C# 12 primary constructors, caches, and `IHostedService`/`BackgroundService` workers.
- `ELMT003`: Dapper execution without tenant/organization/multi-plane parameters + `.editorconfig` customization + CodeFix.
- `ELMT004`: Superuser connection string detection (`postgres`, `sa`, `root`, `sys`, `system`, etc.) across literals, interpolations, concatenations, and URIs.

### 3.4 Native AOT Smoke Test (`AotSmokeTest`)

- Compiles and executes under `PublishAot=true` in CI (`aot-smoke-test.yml`) across the 13 AOT-compatible runtime packages (`SqlServer` and `Oracle` are explicitly `IsAotCompatible=false` due to upstream driver reflection).

---

## 4. Mutation Testing — Stryker.NET Configuration

### Threshold Policy

| Level | Score Threshold | Meaning |
| :--- | :---: | :--- |
| **High** | `>= 100%` | All mutants killed |
| **Low** | `>= 98%` | Acceptable |
| **Break** | `< 95%` | Gate fails — blocks publish |

### Execution

Mutation testing runs across all **16 production packages** (`16` `stryker*-config.json` profiles enforced 1:1 by `scripts/verify-compliance.ps1`) via a GitHub Actions matrix (`mutation-testing.yml`, `concurrency: 2`). Results are evaluated by `scripts/verify-mutation-gate.js`, blocking `publish.yml` if any package drops below `95%`.

### Running Locally

```bash
dotnet tool restore
dotnet build EricksonLopez.MultiTenancy.slnx --configuration Release

# Core package
dotnet stryker --config-file stryker-config.json

# Specific package (e.g., Caching or PostgreSQL)
dotnet stryker --config-file stryker-caching-config.json
dotnet stryker --config-file stryker-postgresql-config.json
```

---

## 5. Coverage Collection

Code coverage is collected using **Coverlet** (`coverlet.msbuild` and `coverlet.collector`) in `opencover` (SonarCloud) and `cobertura` (Codecov) formats:

```bash
dotnet test EricksonLopez.MultiTenancy.slnx \
  --configuration Release \
  --no-build \
  --collect:"XPlat Code Coverage" \
  -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Format=opencover,cobertura
```
