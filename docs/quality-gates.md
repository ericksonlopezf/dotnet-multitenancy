# Quality Gates & DevSecOps Verification — EricksonLopez.MultiTenancy

> **Ecosystem**: `EricksonLopez.MultiTenancy` (`v3.0.0`, 16 Production Packages)  
> **Enforcement**: Automated GitHub Actions CI / Pull Request & Release Blocking Gates  
> **Zero-Tolerance Standards**: `>= 95%` (Target `100%`) Mutation Kill Rate, Native AOT Smoke Verification, Zero Compiler Warnings  

---

## 1. Quality Gates Overview

The `EricksonLopez.MultiTenancy` ecosystem operates under a non-negotiable **Zero-Tolerance Quality Policy**. Changes cannot merge or ship to NuGet.org unless all 8 automated gates pass:

```text
[Quality Gate Pipeline]
├── 1. Code Compilation (TreatWarningsAsErrors=true, WarningLevel=5, net10.0 + netstandard2.0 Analyzers)
├── 2. Code Formatting (dotnet format --verify-no-changes)
├── 3. Repository Governance (Kebab-case docs, link integrity, MIT headers, 16-package parity)
├── 4. Code Coverage (Coverlet OpenCover & Cobertura across 19 test projects)
├── 5. SonarCloud Static Analysis (Zero Bugs, Zero Vulnerabilities, Zero Hotspots)
├── 6. Native AOT Smoke Test (PublishAot=true native binary execution)
├── 7. Stryker.NET Mutation Gate (16/16 packages, break: 95%, high: 100%)
└── 8. Performance Benchmark Regression Gate (scripts/verify-benchmark-gate.ps1)
```

---

## 2. Gate 1: Code Compilation, Trim & Roslyn Analyzer Invariants

- **Tool**: .NET SDK (`dotnet build --configuration Release`)
- **Settings**:
  - `TargetFramework`: `net10.0` (`netstandard2.0` for `Analyzers`)
  - `TreatWarningsAsErrors=true`, `WarningLevel=5`, `Nullable=enable`
  - `IsAotCompatible=true` & `EnableTrimAnalyzer=true` across all 13 AOT-capable runtime packages (`SqlServer` and `Oracle` explicitly set `IsAotCompatible=false` due to upstream driver reflection)
  - `NuGetAudit=true`, `NuGetAuditMode=all`, `NuGetAuditLevel=low`
- **Enforcement**: Build fails immediately on any compiler warning, nullable mismatch, Roslyn analyzer diagnostic (`ELMT001`–`ELMT004`), or trim violation.

---

## 3. Gate 2: Code Formatting & Style

- **Tool**: `dotnet format`
- **Execution**: `dotnet format --verify-no-changes`
- **Enforcement**: Rejects unformatted C# code or `.editorconfig` style violations.

---

## 4. Gate 3: Documentation & Repository Governance Compliance

- **Tools**: `scripts/verify-compliance.ps1`, `scripts/verify-links.ps1`, `scripts/verify-doc-naming.ps1`, `scripts/verify-headers.ps1`
- **Invariants**:
  1. All markdown files in `docs/` strictly match lowercase `^[a-z0-9]+(-[a-z0-9]+)*\.md$` (e.g., `docs/adr/readme.md`).
  2. Zero broken relative or repository links (`exact` case-sensitive path verification).
  3. Canonical MIT copyright header present across source, script, and workflow files.
  4. Zero `[Obsolete]` attributes in production code (`src/`) and one primary type per `.cs` file.
  5. All 16 `src/` packages documented in `README.md` and paired 1:1 with `stryker*-config.json` profiles.

---

## 5. Gate 4: Test Coverage & SonarCloud

- **Tools**: Coverlet + SonarScanner + Codecov across all **19 test projects**
- **Target**: `>= 95%` (target `100%`) Line and Branch Coverage.
- **SonarCloud Invariants**:
  - Quality Gate Status: **PASSED**
  - Bugs: **0**, Vulnerabilities: **0**, Security Hotspots: **0**

---

## 6. Gate 5: Native AOT Smoke Test Gate

- **Workflow**: `.github/workflows/aot-smoke-test.yml`
- **Action**:
  1. Publishes `tests/EricksonLopez.MultiTenancy.AotSmokeTest` with `PublishAot=true` and `-p:TreatWarningsAsErrors=true`.
  2. Executes the compiled native executable and asserts exit code `0`.

---

## 7. Gate 6: Stryker.NET Mutation Quality Gate

- **Workflow**: `.github/workflows/mutation-testing.yml`
- **Scripts**: `scripts/record-stryker-result.js`, `scripts/verify-mutation-gate.js`
- **Threshold Policy**:
  - `high`: `100%`
  - `low`: `98%`
  - `break`: `95%` (Hard failure blocking `publish.yml`)
- **Coverage Scope**: All **16 production packages** (`concurrency: 2`).

---

## 8. Gate 7: Benchmark Performance Regression Gate

- **Workflow**: `.github/workflows/benchmark-regression-gate.yml`
- **Script**: `scripts/verify-benchmark-gate.ps1` (tested by `scripts/verify-benchmark-gate.test.ps1`)
- **Action**: Compares BenchmarkDotNet JSON output (`--exporters json`) against `benchmarks/results/baseline.json` for latency and zero-allocation hot-path regressions.
