# Security Policy

## Supported Versions

We provide active maintenance and security updates according to the release support lifecycle below:

| Version | Supported Target Frameworks | Security Support Status |
| :--- | :--- | :--- |
| **3.0.x** | `.NET 10.0 LTS` (`netstandard2.0` for Analyzers) | :white_check_mark: Staged Candidate (`main`) / Supported |
| **2.0.x** | `.NET 10.0 LTS` | :warning: Latest NuGet.org Stable Baseline (Security Fixes) |
| **< 2.0** | All | :x: End of Life |

---

## Reporting a Vulnerability

We take the security of `EricksonLopez.MultiTenancy` seriously. If you discover a vulnerability or potential cross-tenant data leakage vector, please follow these steps:

1. **Do NOT disclose the issue publicly** (e.g., via GitHub Issues, Discussions, or social media).
2. Send an email to [ericksonlopezf@gmail.com](mailto:ericksonlopezf@gmail.com) with the subject: `[SECURITY] Potential vulnerability in EricksonLopez.MultiTenancy`.
3. Include in your report:
   - Package name and version.
   - Target framework and runtime environment.
   - Minimal reproduction project or proof-of-concept code.
   - Detailed impact analysis (e.g., tenant spoofing, async context bleed, connection pool leakage).
4. You will receive an initial response acknowledging receipt within 48 hours.
5. Once verified, a patched release will be published and credited in our security advisories.

---

## Supply Chain Security

The `EricksonLopez.MultiTenancy` ecosystem implements modern DevSecOps supply chain security controls:

- **Sigstore Provenance Attestation:** Published packages include SLSA build provenance attestations generated via `actions/attest-build-provenance` in GitHub Actions (`publish.yml`).
- **NuGet Trusted Publishing (OIDC):** Package publishing uses passwordless OpenID Connect (OIDC) federation directly with NuGet.org, eliminating long-lived static API keys.
- **Central Package Management (CPM) & Vulnerability Auditing:** All NuGet dependency versions are centrally pinned in `Directory.Packages.props` with `<NuGetAudit>true</NuGetAudit>` (`NuGetAuditMode=all`, `NuGetAuditLevel=low`).
- **Deterministic & SourceLink Builds:** Packages are built with `<Deterministic>true</Deterministic>`, `<ContinuousIntegrationBuild>true</ContinuousIntegrationBuild>`, SourceLink repository metadata, and `.snupkg` symbol packages for verifiable source traceability.

### Note on OSS Assembly Strong-Naming (`EricksonLopez.snk`)

Assemblies are strong-named (`EricksonLopez.snk`) solely to provide **CLR assembly identity compatibility (`PublicKeyToken`)** so strong-named enterprise .NET applications can reference `EricksonLopez.MultiTenancy.*` packages without compiler errors (`CS8002`). Per [Microsoft's official strong-naming security guidance](https://learn.microsoft.com/dotnet/standard/assembly/strong-named), `.snk` strong-naming is **not** a cryptographic tamper-resistance mechanism or supply-chain authenticity boundary on modern .NET; artifact authenticity and provenance are enforced by **NuGet OIDC Trusted Publishing** and **Sigstore SLSA build provenance attestations**.

---

## Security Boundaries and Invariants

When deploying `EricksonLopez.MultiTenancy`, uphold the following defense-in-depth invariants:

1. **Application Context Is Not Data-Tier Isolation:** Resolving a tenant in .NET does not isolate storage by itself. Always enforce database-tier isolation (e.g., PostgreSQL `FORCE ROW LEVEL SECURITY` with `SET LOCAL`, SQL Server `SECURITY POLICY`, Oracle `DBMS_RLS` VPD, MySQL/MariaDB invoker-function views with triggers and base-table privilege revocation, or SQLite database-per-tenant files).
2. **Claims Precedence & Fail-Closed Conflict Detection (ADR-003, ADR-008):** Authenticated principal claims always supersede untrusted transport headers (`X-Tenant-ID`), hosts, or routes. All registered strategies are evaluated without short-circuiting; disagreeing strategies fail closed with `TenantResolutionConflictException` / `HTTP 409 Conflict`.
3. **5-Plane Execution Separation (`ExecutionPlane`):** Control, Tenant, M2M, and Bootstrap execution planes enforce strict mutual exclusion via `MultiPlaneContextValidator` so administrative, human-tenant, service-principal, and offline bootstrap contexts never cross-contaminate.
4. **Scoped & Lexical Lifecycle Isolation:** `ITenantContextAccessor` is **Scoped** (`ScopedTenantContextAccessor`, write-once per scope), while background/multi-plane lexical scopes (`ITenantScopeFactory`, `MultiTenantJobExecutor`) deterministically restore state on disposal.
5. **No Implicit SQL Rewriting & Compile-Time Guardians (ADR-007):** Queries explicitly parameterize tenant boundaries alongside database policies, guarded at compile time by Roslyn analyzers `ELMT001`–`ELMT004`.
