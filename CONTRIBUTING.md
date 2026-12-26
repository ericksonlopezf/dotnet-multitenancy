# Contributing to EricksonLopez.MultiTenancy

Thank you for your interest in contributing to `EricksonLopez.MultiTenancy`. This document outlines the technical guidelines, development setup, coding standards, and pull request workflow.

---

## 1. Prerequisites

- **.NET SDK:** .NET 10.0 SDK (`10.0.100+`; all 15 runtime libraries target pure `net10.0` LTS; `EricksonLopez.MultiTenancy.Analyzers` targets `netstandard2.0`).
- **Node.js:** Node.js 20+ (required for running `scripts/verify-mutation-gate.js` and its unit tests).
- **PowerShell:** Windows PowerShell 5.1+ or PowerShell 7+ (`pwsh`) for governance verification scripts (`scripts/verify-*.ps1`).
- **IDE:** Visual Studio 2022 (v17.12+), JetBrains Rider 2024.3+, or VS Code with C# Dev Kit.
- **Git:** Git 2.40+ configured with commit signing keys (recommended).

---

## 2. Solution Structure

The repository uses the `.slnx` solution format (`EricksonLopez.MultiTenancy.slnx`) containing **16 production libraries**, **1 interactive showcase sample**, **1 BenchmarkDotNet suite**, and **18 test projects** (`36` projects total):

```
src/
  ├── EricksonLopez.MultiTenancy.Abstractions/
  ├── EricksonLopez.MultiTenancy/
  ├── EricksonLopez.MultiTenancy.Analyzers/
  ├── EricksonLopez.MultiTenancy.AspNetCore/
  ├── EricksonLopez.MultiTenancy.Authentication/
  ├── EricksonLopez.MultiTenancy.Caching/
  ├── EricksonLopez.MultiTenancy.Configuration/
  ├── EricksonLopez.MultiTenancy.Dapper/
  ├── EricksonLopez.MultiTenancy.MariaDb/
  ├── EricksonLopez.MultiTenancy.MySql/
  ├── EricksonLopez.MultiTenancy.OpenTelemetry/
  ├── EricksonLopez.MultiTenancy.Oracle/
  ├── EricksonLopez.MultiTenancy.PostgreSql/
  ├── EricksonLopez.MultiTenancy.Sqlite/
  ├── EricksonLopez.MultiTenancy.SqlServer/
  └── EricksonLopez.MultiTenancy.Testing/
samples/
  └── EricksonLopez.MultiTenancy.Showcase/
benchmarks/
  └── EricksonLopez.MultiTenancy.Benchmarks/
tests/
  └── [18 test projects covering unit, adversarial, integration, architecture, analyzers, and Native AOT smoke tests]
```

---

## 3. Build, Test, and Governance Commands

### Restore Dependencies
```bash
dotnet restore EricksonLopez.MultiTenancy.slnx
```

### Build Solution (Release)
```bash
dotnet build EricksonLopez.MultiTenancy.slnx --configuration Release
```

### Run Unit, Adversarial, and Architecture Tests
```bash
dotnet test EricksonLopez.MultiTenancy.slnx --configuration Release --no-build
```

### Run Repository Governance & Link Verification
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-doc-naming.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-links.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-compliance.ps1
```

### Run Tests with Code Coverage Collection
```bash
dotnet test EricksonLopez.MultiTenancy.slnx \
  --configuration Release \
  --no-build \
  --collect:"XPlat Code Coverage" \
  -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Format=opencover,cobertura
```

### Run Mutation Testing (Stryker.NET)
To run mutation testing against a package profile:
```bash
dotnet tool restore
dotnet stryker --config-file stryker-config.json
```

---

## 4. Architectural Invariants

All contributions must uphold the core architectural invariants:

1. **Native AOT & Trimming Discipline (`ADR-011`):** Zero unannotated dynamic reflection or runtime code generation. All 13 AOT-compatible runtime packages must preserve `<IsAotCompatible>true</IsAotCompatible>` and `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>` (`SqlServer` and `Oracle` are the sole driver-limited exceptions).
2. **4-Layer Defense-in-Depth:** Application-level parameterization (`WHERE tenant_id = @TenantId`) and database-tier isolation (`SET LOCAL` RLS, `SESSION_CONTEXT`, VPD, invoker-function views + triggers, or DB-per-tenant) are complementary; neither replaces the other.
3. **Write-Once Scoped & Deterministic Lexical Lifecycles (`ADR-002`, `REJECT-007`):** `ITenantContextAccessor` (`ScopedTenantContextAccessor`) is `Scoped` and write-once per scope. Controlled lexical scopes (`ITenantScopeFactory`, `IMultiPlaneContextAccessor`, `MultiTenantJobExecutor`) must deterministically restore state on `Dispose()` / `DisposeAsync()`, including out-of-order disposal safety.
4. **Claims Precedence & Fail-Closed Conflicts (`ADR-003`, `ADR-008`):** Authenticated principal claims always supersede untrusted headers or routes, and disagreeing strategies must fail closed (`TenantResolutionConflictException` / `HTTP 409 Conflict`).
5. **5-Plane Anti-Contamination (`ExecutionPlane`):** `Control`, `Tenant`, `M2M`, and `Bootstrap` planes must never leak across boundaries (`MultiPlaneContextValidator`).
6. **No Implicit SQL Rewriting (`ADR-007`):** SQL queries remain explicit, auditable, and verifiable by Roslyn analyzers `ELMT001`–`ELMT004`.

---

## 5. Branching and Commit Conventions

### Branch Strategy
- `main`: Production-ready release branch. Releases are tagged and published from here.
- `develop`: Integration branch for ongoing development and feature branches.
- `feat/*`, `fix/*`, `docs/*`, `refactor/*`: Short-lived feature and fix branches.

### Conventional Commits
All commit messages must follow the [Conventional Commits](https://www.conventionalcommits.org/) specification:

- `feat: add tenant distributed cache key-partitioning decorator`
- `fix: prevent context leakage on out-of-order scope disposal`
- `docs: document MySQL invoker-function view and trigger isolation`
- `test: add adversarial multi-plane boundary tests`
- `refactor: optimize TenantId span parsing`

---

## 6. Pull Request Guidelines

Before submitting a Pull Request:

1. Ensure the solution compiles with zero warnings (`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`).
2. Verify all 18 test projects pass (`dotnet test`) and governance scripts exit `0`.
3. Ensure test coverage and Stryker mutation scores satisfy the break threshold (`>= 95%`, target `100%`).
4. Update XML documentation comments for any new public API members (`<GenerateDocumentationFile>true</GenerateDocumentationFile>`) and keep `PublicAPI.*.txt` synchronized.
5. Ensure all documentation files in `docs/` are 100% in English and follow strict lowercase `kebab-case.md` naming.
6. Complete the checklist in `.github/PULL_REQUEST_TEMPLATE.md`.

---

## 7. Community & Code of Conduct

Please review our [Code of Conduct](CODE_OF_CONDUCT.md) and [Security Policy](SECURITY.md) before participating.
