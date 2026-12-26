# Benchmark Results & Competitive Evidence — EricksonLopez.MultiTenancy

> **Benchmark Tool**: BenchmarkDotNet v0.15.8  
> **Host Environment**: Windows 11 (AMD Ryzen 7 9800X3D 4.70GHz, 8 logical/physical cores)  
> **Target Runtime**: .NET 10.0.14 (X64 RyuJIT x86-64-v4)  
> **Job**: ShortRun (`IterationCount=3`, `WarmupCount=3`, `LaunchCount=1`)

---

## 1. Competitive Resolution & Allocation Profile

Measured comparison of `EricksonLopez.MultiTenancy` hot paths against conventional ambient dictionary and reflection-based multitenancy patterns:

| Method | Mean | Allocated | Zero-Alloc Gate |
|---|---:|---:|:---:|
| **`EricksonLopez_StronglyTypedId_Create`** | **1.22 ns** | **0 B** | ✅ `0 B` |
| `EricksonLopez_ScopedAccessor_GetContext` | 0.17 ns | **0 B** | ✅ `0 B` |
| `EricksonLopez_TenantId_StructEquality` | 0.01 ns | **0 B** | ✅ `0 B` |
| `Conventional_AmbientAsyncLocal_DictionaryLookup` | 5.28 ns | 0 B | — |
| `Conventional_ConcurrentDictionary_CacheLookup` | 3.43 ns | 0 B | — |
| `Conventional_Regex_SubdomainExtraction` | 73.11 ns | 432 B | — |
| `Conventional_String_Boxing_And_Concatenation` | 37.10 ns | 232 B | — |

---

## 2. Multi-Strategy Resolution & Conflict Detection

| Method | Mean | Allocated | Zero-Alloc Gate |
|---|---:|---:|:---:|
| **`SingleStrategy_Header_Resolve`** | **57.78 ns** | **0 B** | ✅ `0 B` |
| `SingleStrategy_Claim_Resolve` | 51.77 ns | 80 B | — |
| `SingleStrategy_BasePath_Resolve` | 201.25 ns | **0 B** | ✅ `0 B` |
| `MultiStrategy_Sequential_Fallback` | 375.05 ns | 512 B | — |
| `MultiStrategy_FailClosed_ConflictDetection` | 375.16 ns | 512 B | — |

---

## 3. High-Concurrency Tenant Store (1,000 Tenants)

| Method | Mean | Allocated |
|---|---:|---:|
| `Parallel_GetTenantById_10K` | 3.94 ns | 88 B |
| `Parallel_GetTenantByIdentifier_10K` | 7.37 ns | 88 B |
| `Concurrent_WhenAll_BatchedLookup` | 19.67 ns | 130 B |
| `GetTenantAsync_Hit` | 15.67 ns | 176 B |
| `GetTenantAsync_Miss` | 36.28 ns | 424 B |
| `GetTenantByIdentifierAsync_Hit` | 17.20 ns | 176 B |

---

## 4. Relational Database Session & Parameter Injection

| Method | Mean | Allocated |
|---|---:|---:|
| `Create_DynamicParameters_Manual` | 19.10 ns | 384 B |
| `Create_TenantParameters_Extension` | 38.05 ns | 504 B |
| `WithTenant_Existing_Parameters` | 56.72 ns | 616 B |
| `Dapper_CreateTenantParameters` | 36.65 ns | 504 B |
| `Dapper_WithTenant_Extension` | 78.20 ns | 736 B |
| `PostgreSql_SetLocal_RlsContext` | 112.68 ns | 496 B |
| `SqlServer_SetSessionContext` | 66.05 ns | 424 B |

---

## 5. Core Primitive Microbenchmarks

| Method | Mean | Allocated | Zero-Alloc Gate |
|---|---:|---:|:---:|
| `TenantId_Create_FromGuid` | 1.19 ns | **0 B** | ✅ `0 B` |
| `TenantId_TryCreate_FromString` | 22.89 ns | **0 B** | ✅ `0 B` |
| `TenantId_TryCreate_FromSpan` | 23.06 ns | **0 B** | ✅ `0 B` |
| `TenantId_Equality` | 0.00 ns | **0 B** | ✅ `0 B` |
| `ContextAccessor_GetContext` | 0.20 ns | **0 B** | ✅ `0 B` |
| `ContextAccessor_IsResolved` | 1.61 ns | **0 B** | ✅ `0 B` |

---

## 6. Architectural Key Takeaways

1. **Zero-Allocation Core Hot Paths**: All `TenantId` creation/parsing (`Create`, `TryCreate` from `string` or `ReadOnlySpan<char>`), equality checks, `ScopedTenantContextAccessor` lookups, and header/base-path strategies execute with **0 B heap allocation**.
2. **Fail-Closed Security at Sub-Microsecond Cost**: Multi-strategy conflict detection executes in **~375 ns** with deterministic fail-closed semantics.
3. **High-Throughput Concurrency**: Concurrent 10K store lookups sustain **~3.9–7.4 ns/op** across 1,000 tenant partitions.
