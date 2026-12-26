# CI/CD Pipelines & Quality Gates — EricksonLopez.MultiTenancy

This document provides a technical overview of the automated continuous integration, continuous delivery (CI/CD), quality gates, and supply chain security architecture for `EricksonLopez.MultiTenancy` (`v3.0.0`).

---

## 1. CI/CD Architecture Flow

```mermaid
flowchart TD
    subgraph CI["1. Continuous Integration (ci.yml / dotnet-build-test.yml / repo-compliance.yml)"]
        TriggerCI["Push / PR to main, develop"] --> Governance["verify-compliance / verify-links / verify-doc-naming"]
        Governance --> Restore["dotnet restore (.slnx)"]
        Restore --> Build["dotnet build --configuration Release"]
        Build --> Test["dotnet test (18 Test Projects + Coverage)"]
        Test --> Sonar["SonarCloud Static Analysis"]
        Test --> Codecov["Codecov Coverage Upload"]
        Build --> AotGate["Native AOT Smoke Test (aot-smoke-test.yml)"]
        Build --> ArchTests["ArchUnitNET & BCL Reflection Verification"]
        Build --> RoslynTests["Roslyn Analyzers (ELMT001-ELMT004)"]
    end

    subgraph Mutation["2. Weekly & Dispatch Mutation Testing (mutation-testing.yml)"]
        TriggerMut["Schedule (Mon 04:00 UTC) / workflow_dispatch"] --> StrykerMatrix["Stryker.NET Matrix (16 Packages)"]
        StrykerMatrix --> EvalGate["scripts/verify-mutation-gate.js"]
        EvalGate --> StatusCheck["GitHub Commit Status: mutation-testing/stryker (≥95% Threshold)"]
    end

    subgraph Release["3. Release Automation & Publishing (release-please.yml / publish.yml)"]
        MergePR["Merge Release PR to main"] --> ReleasePlease["release-please-action"]
        ReleasePlease --> CreateTag["Create Git Tag vX.Y.Z & GitHub Release"]
        CreateTag --> TriggerPublish["Trigger publish.yml"]
        TriggerPublish --> ValidateGate["Validate Stryker Quality Gate Status"]
        ValidateGate --> Pack["dotnet pack (16 Packages)"]
        Pack --> Sigstore["actions/attest-build-provenance (SLSA Attestation)"]
        Sigstore --> NuGetOIDC["NuGet/login@v1 (OIDC Authentication)"]
        NuGetOIDC --> PushNuGet["dotnet nuget push to NuGet.org"]
    end
```

---

## 2. GitHub Actions Workflows

### 1. `ci.yml`, `repo-compliance.yml` & `dotnet-build-test.yml` (Reusable)
- **Triggers:** Push and Pull Request targeting `main` or `develop`.
- **Primary Steps:**
  1. Executes repository governance checks (`scripts/verify-compliance.ps1`, `scripts/verify-doc-naming.ps1`, `scripts/verify-links.ps1`, `scripts/verify-headers.ps1`).
  2. Sets up the .NET 10.0 SDK environment (`net10.0` target framework; `netstandard2.0` for `Analyzers`).
  3. Restores the assembly Strong Name Key from secret `SNK_KEY` (`EricksonLopez.snk`).
  4. Sets up Java 17 and executes SonarCloud analysis (`ericksonlopezf_dotnet-multitenancy`).
  5. Builds the 36-project solution in `Release` configuration with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`.
  6. Executes unit, adversarial, integration, and architecture test suites across 18 test projects with XPlat Code Coverage (`opencover`, `cobertura`).
  7. Uploads test `.trx` artifacts and publishes coverage reports to Codecov.

#### Reusable Workflow Contract (`dotnet-build-test.yml`)

| Input | Type | Default | Required | Description |
| :--- | :---: | :---: | :---: | :--- |
| `dotnet-version` | `string` | `"10.0.x"` | No | .NET SDK version to install |
| `test-filter` | `string` | `""` | No | xUnit filter expression (e.g., `Category!=Integration`) |
| `test-project` | `string` | `""` | No | Path to a specific test project. Empty = run entire solution |
| `upload-coverage` | `boolean` | `true` | No | Whether to upload coverage artifacts to Codecov |
| `artifact-name` | `string` | `"test-results"` | No | Name of the uploaded test results artifact |

| Secret | Required | Description |
| :--- | :---: | :--- |
| `SNK_KEY` | No | Base64-encoded Strong Name Key (`EricksonLopez.snk`) for CLR assembly identity compatibility |
| `CODECOV_TOKEN` | No | Codecov upload token |
| `SONAR_TOKEN` | No | SonarCloud analysis token |

**Artifacts Produced:** `{artifact-name}` — directory containing `.trx` test result files and `coverage.opencover.xml` / `coverage.cobertura.xml`.

**Workflow Dependencies:** Called by `ci.yml` and `publish.yml` via `uses:` reference.

### 2. `mutation-testing.yml`
- **Triggers:** Weekly cron schedule (`0 4 * * 1`) and manual `workflow_dispatch`.
- **Matrix Strategy:** Executes Stryker.NET across all **16 production packages** in parallel (`concurrency: 2`).
- **Threshold Policy:**
  - **High:** `>= 100%` (:white_check_mark: High)
  - **Low:** `>= 98%` (:yellow_circle: Low)
  - **Break:** `< 95%` (:x: Failed — Stryker exits non-zero)
- **Consolidated Gate:** Evaluates consolidated score across all 16 JSON summaries via `scripts/verify-mutation-gate.js` and posts a GitHub commit status (`mutation-testing/stryker`).

### 3. `aot-smoke-test.yml` & `benchmark-regression-gate.yml`
- **`aot-smoke-test.yml`:** Publishes `tests/EricksonLopez.MultiTenancy.AotSmokeTest` with `PublishAot=true` and executes the compiled native binary to verify trim/AOT invariants.
- **`benchmark-regression-gate.yml`:** Runs BenchmarkDotNet JSON exports and enforces latency/allocation regression thresholds via `scripts/verify-benchmark-gate.ps1` against `benchmarks/results/baseline.json`.

### 4. `release-please.yml` & `publish.yml`
- **`release-please.yml`:** Parses Conventional Commits on `main`, updates `VersionPrefix` in `Directory.Build.props`, and manages release PRs/tags.
- **`publish.yml`:**
  1. Resolves semantic version from `workflow_dispatch` input, Git tag `v*.*.*`, or `Directory.Build.props`.
  2. Verifies the Stryker mutation gate (`scripts/verify-mutation-gate.js`).
  3. Builds, tests, and packs all **16 NuGet packages** (including `EricksonLopez.MultiTenancy.Caching`) into `./nupkgs`.
  4. Generates SLSA-compliant Sigstore Provenance Attestations (`actions/attest-build-provenance`).
  5. Authenticates with NuGet.org using passwordless OIDC (`NuGet/login@v1`) and pushes packages with `--skip-duplicate`.
  6. Publishes the GitHub Release with all 16 package artifacts.

---

## 3. Required Secrets

| Secret Name | Description | Used In Workflow |
| :--- | :--- | :--- |
| `SNK_KEY` | Base64-encoded Strong Name Key (`EricksonLopez.snk`) for CLR `PublicKeyToken` assembly identity | `dotnet-build-test.yml`, `aot-smoke-test.yml`, `publish.yml` |
| `CODECOV_TOKEN` | Token for uploading coverage reports to Codecov | `dotnet-build-test.yml`, `publish.yml` |
| `SONAR_TOKEN` | Token for SonarCloud code analysis | `dotnet-build-test.yml` |
| `GITHUB_TOKEN` | Scoped GitHub Actions token for status checks and releases | All workflows |
| OIDC Trust | Federated OpenID Connect role for `ericksonlopezf` on NuGet.org | `publish.yml` |

---

## 4. Quality Gates Summary

1. **Compiler Warnings:** Zero warnings allowed (`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, `AnalysisLevel=10.0-recommended`).
2. **Code Coverage:** Verified across 18 test projects via Coverlet and Codecov.
3. **Mutation Testing:** Per-package and consolidated Stryker.NET mutation thresholds (`100` high / `98` low / `95` break) across all 16 `src/` packages.
4. **Architecture Tests:** Enforced by ArchUnitNET and BCL `System.Reflection` (`EricksonLopez.MultiTenancy.ArchitectureTests`) to prevent cross-layer dependency contamination.
5. **Roslyn Analyzers:** `ELMT001`, `ELMT002`, `ELMT003`, and `ELMT004` ship with code fixes to prevent multi-tenant defects at compile time.
6. **Supply Chain Authenticity:** Sigstore SLSA build provenance attestations and passwordless NuGet OIDC Trusted Publishing (with `.snk` strong-naming strictly for CLR assembly identity compatibility).

> For the detailed per-package quality tracking matrix and test suite descriptions, see [testing-strategy.md](testing-strategy.md).

---

## 5. Branch Strategy

| Branch | Purpose |
| :--- | :--- |
| `main` | Production-ready release branch. All releases are tagged and published from here. |
| `develop` | Integration branch for ongoing development. CI runs on push and PRs targeting this branch. |
| `feat/*` | Short-lived feature branches. Merged via Pull Request. |
| `fix/*` | Bug fix branches. Merged via Pull Request. |
| `docs/*` | Documentation-only changes. |
| `refactor/*` | Refactoring without behavior changes. |

---

## 6. Release Strategy

### Versioning

- **Scheme:** [Semantic Versioning](https://semver.org/) (`MAJOR.MINOR.PATCH`).
- **Version Source:** `<VersionPrefix>3.0.0</VersionPrefix>` in `Directory.Build.props`.
- **Pre-release Detection:** `publish.yml` sets `prerelease: true` if the version string contains a `-` (e.g., `3.2.0-rc.1`).

### Release Automation Flow

```mermaid
sequenceDiagram
    participant Dev as Developer
    participant GH as GitHub (main)
    participant RP as release-please
    participant Pub as publish.yml
    participant NuGet as NuGet.org

    Dev->>GH: Push Conventional Commit (feat: / fix:)
    GH->>RP: Trigger release-please.yml
    RP->>GH: Create/Update Release PR (chore(release): vX.Y.Z)
    Dev->>GH: Merge Release PR
    GH->>RP: release-please creates GitHub Release + Git Tag vX.Y.Z
    RP->>Pub: workflow_dispatch (version=X.Y.Z)
    Pub->>Pub: Validate Stryker Mutation Gate
    Pub->>Pub: Build + Test + Pack (16 packages)
    Pub->>Pub: Sigstore SLSA Provenance Attestation
    Pub->>NuGet: OIDC Push (skip-duplicate)
    Pub->>GH: Create GitHub Release with artifacts
```

---

## 7. Supply Chain Security & Assembly Identity

| Mechanism | Role & Security Boundary | Status |
| :--- | :--- | :---: |
| **Sigstore SLSA Attestation** | `actions/attest-build-provenance` generates cryptographic SLSA build provenance for published artifacts | ✅ Active |
| **NuGet Trusted Publishing (OIDC)** | `NuGet/login@v1` authenticates with NuGet.org via GitHub OIDC federation — zero static API keys | ✅ Active |
| **Central Package Management (CPM)** | All NuGet dependency versions centrally pinned in `Directory.Packages.props` with `NuGetAudit=true` | ✅ Active |
| **SourceLink & Symbols** | `PublishRepositoryUrl=true`, `EmbedUntrackedSources=true`, `.snupkg` symbol packages | ✅ Active |
| **Deterministic Builds** | `<Deterministic>true</Deterministic>` and `<ContinuousIntegrationBuild>true</ContinuousIntegrationBuild>` | ✅ Active |
| **Strong Name Signing (`EricksonLopez.snk`)** | Provides CLR `PublicKeyToken` **assembly identity compatibility** for strong-named consumers *(not a cryptographic tamper-resistance mechanism per Microsoft guidance)* | ✅ Active |
