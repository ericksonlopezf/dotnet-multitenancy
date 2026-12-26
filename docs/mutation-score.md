# Mutation Testing Score — EricksonLopez.MultiTenancy

> **Version**: `v3.0.0`  
> **Tool**: Stryker.NET `5.0.0` (`dotnet-stryker`)  
> **CI Gate**: `mutation-testing.yml` & `scripts/verify-mutation-gate.js` — build exits non-zero when score `< 95%` (`break: 95`)

---

## 1. Empirical Score Summary (All 16 Production Packages — `v3.0.0`)

Measured with Stryker.NET `5.0.0` (`Standard` mutation level, `--configuration Release`):

| Package / Scope | Profile Config | Killed | Timeout | Survived | NoCov | Total Active | Mutation Score | Status |
|:---|:---|---:|---:|---:|---:|---:|---:|:---:|
| `EricksonLopez.MultiTenancy.Abstractions` | `stryker-abstractions-config.json` | 322 | 4 | 5 | 0 | 331 | **98.49%** | ✅ PASS |
| `EricksonLopez.MultiTenancy` (Core) | `stryker-config.json` | 640 | 16 | 22 | 1 | 679 | **96.61%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.Analyzers` | `stryker-analyzers-config.json` | 1,010 | 6 | 33 | 7 | 1,056 | **96.21%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.AspNetCore` | `stryker-aspnetcore-config.json` | 1,282 | 5 | 64 | 1 | 1,352 | **95.19%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.Authentication` | `stryker-authentication-config.json` | 127 | 0 | 4 | 0 | 131 | **96.95%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.Caching` | `stryker-caching-config.json` | 53 | 2 | 0 | 0 | 55 | **100.00%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.Configuration` | `stryker-configuration-config.json` | 63 | 1 | 2 | 0 | 66 | **96.97%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.Dapper` | `stryker-dapper-config.json` | 140 | 2 | 2 | 0 | 144 | **98.61%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.MariaDb` | `stryker-mariadb-config.json` | 79 | 3 | 2 | 0 | 84 | **97.62%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.MySql` | `stryker-mysql-config.json` | 81 | 1 | 2 | 0 | 84 | **97.62%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.OpenTelemetry` | `stryker-opentelemetry-config.json` | 68 | 5 | 0 | 0 | 73 | **100.00%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.Oracle` | `stryker-oracle-config.json` | 134 | 2 | 5 | 1 | 142 | **95.77%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.PostgreSql` | `stryker-postgresql-config.json` | 1,340 | 1 | 63 | 4 | 1,408 | **95.24%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.Sqlite` | `stryker-sqlite-config.json` | 234 | 11 | 7 | 4 | 256 | **95.70%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.SqlServer` | `stryker-sqlserver-config.json` | 104 | 2 | 3 | 0 | 109 | **97.25%** | ✅ PASS |
| `EricksonLopez.MultiTenancy.Testing` | `stryker-testing-config.json` | 286 | 2 | 8 | 0 | 296 | **97.30%** | ✅ PASS |
| **Global Ecosystem Matrix (16/16 Packages)** | **`mutation-testing.yml`** | **5,983** | **62** | **222** | **18** | **6,266** | **96.47%** | ✅ **`break: 95`** |

---

## 2. CI Thresholds & Anti-Gaming Policy

```json
"thresholds": {
    "high": 100,
    "low": 98,
    "break": 95
}
```

`scripts/verify-compliance.ps1` enforces 1:1 parity between all **16 `src/` packages** and their Stryker profile JSON files, enforces `100/98/95` thresholds (`min 80%`), and forbids anti-gaming `ignore-methods` exclusions on guard clauses or exception helpers (`ThrowIf*`, `*Exception*`, `*Guard*`).

---

## 3. Running Mutation Tests Locally

Run from the **repository root**:

```bash
dotnet tool restore

# Core package
dotnet stryker --config-file stryker-config.json

# Distributed cache package
dotnet stryker --config-file stryker-caching-config.json

# PostgreSQL RLS package
dotnet stryker --config-file stryker-postgresql-config.json
```

Output reports are written to `StrykerOutput/<package>/reports/mutation-report.json`.

---

## 4. Exclusion Rationale & Equivalent Mutants Policy

Excluded methods in `stryker-*.json` are strictly limited to non-behavioral compiler/infrastructure hooks:
- `ConfigureAwait`
- `Dispose` / `SuppressFinalize`
- `ConfigureGeneratedCodeAnalysis`
- `EnableConcurrentExecution`
