# ADR-011: Native AOT and Trimming Invariants

## Status
Accepted

## Date
2026-09-04 (Synchronized for `v3.0.0`)

## Context
Cloud-native .NET microservices increasingly target **Native AOT (`PublishAot=true`)** and assembly trimming (`PublishTrimmed=true`) to achieve fast cold starts, minimal container footprints, and predictable latency without JIT warm-up spikes.

Legacy multi-tenancy frameworks rely on unconstrained runtime reflection (`Type.GetType`, `MakeGenericType`), runtime IL emission (`System.Reflection.Emit.DynamicMethod`), or unannotated configuration binders that fail at runtime under Native AOT (`IL2026`, `IL3050`). At the same time, certain enterprise relational ADO.NET drivers have not yet achieved upstream Native AOT readiness.

## Decision
We enforce **honest, verifiable Native AOT and Trimming invariants** across the 16-package `EricksonLopez.MultiTenancy` (`v3.0.0`) ecosystem:

1. **13 of 15 Runtime Packages Enforce `IsAotCompatible=true` & `EnableTrimAnalyzer=true`:**
   - `EricksonLopez.MultiTenancy.Abstractions`
   - `EricksonLopez.MultiTenancy` (Core; use `JsonSerializerContext` / `JsonTypeInfo<TTenant>` for custom `HttpRemoteTenantStore<TTenant>` models)
   - `EricksonLopez.MultiTenancy.AspNetCore`
   - `EricksonLopez.MultiTenancy.Authentication`
   - `EricksonLopez.MultiTenancy.Caching`
   - `EricksonLopez.MultiTenancy.Configuration`
   - `EricksonLopez.MultiTenancy.Dapper` *(see Dapper materialization caveat below)*
   - `EricksonLopez.MultiTenancy.PostgreSql`
   - `EricksonLopez.MultiTenancy.MySql`
   - `EricksonLopez.MultiTenancy.MariaDb`
   - `EricksonLopez.MultiTenancy.Sqlite`
   - `EricksonLopez.MultiTenancy.OpenTelemetry`
   - `EricksonLopez.MultiTenancy.Testing`
2. **Explicit Upstream Driver Exclusions (`IsAotCompatible=false`):**
   - `EricksonLopez.MultiTenancy.SqlServer` and `EricksonLopez.MultiTenancy.Oracle` explicitly declare `<IsAotCompatible>false</IsAotCompatible>` because their upstream database drivers (`Microsoft.Data.SqlClient` and `Oracle.ManagedDataAccess.Core`) rely on internal reflection and dynamic code not supported under `PublishAot=true`. We never misrepresent driver-blocked packages as Native AOT-compatible.
3. **`EricksonLopez.MultiTenancy.Dapper` & Query Materialization Under `PublishAot=true`:**
   - All parameter builders in `EricksonLopez.MultiTenancy.Dapper` (`CreateTenantParameters`, `WithTenant`, `WithOrganization`, `CreateMultiPlaneParameters`) populate `DynamicParameters` directly without reflection.
   - Because vanilla `Dapper` (`SqlMapper.QueryAsync<T>`) uses `System.Reflection.Emit.DynamicMethod` to materialize result sets and anonymous objects, applications publishing with `PublishAot=true` MUST pair Dapper queries with **`Dapper.AOT`** compile-time interceptors or explicit ADO.NET `DbDataReader` mappers (such as `ExecuteMultiPlaneReadOnlyBatchAsync`).
4. **Compile-Time Roslyn Analyzers (`EricksonLopez.MultiTenancy.Analyzers`):**
   - Targets `netstandard2.0` as a compile-time `DevelopmentDependency` (`IncludeBuildOutput=false`) and is never linked into consumer runtime binaries.
5. **Pure `.NET 10.0 LTS` Baseline & Continuous CI Verification:**
   - All 15 runtime packages target pure `net10.0` with zero preprocessor conditional compilation (`EricksonLopez.MultiTenancy.Analyzers` targets `netstandard2.0`).
   - `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` and `.github/workflows/aot-smoke-test.yml` continuously compile and execute a native binary under `PublishAot=true`.

## Consequences
### Positive
- Honest, compiler-enforced trim and Native AOT guarantees across all 13 AOT-capable runtime packages.
- Clear architectural guidance for `Dapper.AOT` materialization and `SqlServer`/`Oracle` driver constraints.

### Negative
- Applications targeting `SqlServer` or `Oracle` must deploy as standard CoreCLR/ReadyToRun builds until upstream ADO.NET drivers ship full Native AOT support.
