# Tenant, 1:N Holding & Multi-Plane Domain Model — EricksonLopez.MultiTenancy

This document defines the domain taxonomy, structural invariants, and extension contracts in `EricksonLopez.MultiTenancy` (`v3.0.0`) across **1:1 SaaS Tenancy**, **1:N Enterprise Holding Hierarchies**, and **5-Plane Execution Topologies**.

---

## 1. Domain Concept Taxonomy

`EricksonLopez.MultiTenancy` supports both simple **1:1 SaaS** models (where each customer maps to a single `TenantId`) and **1:N Holding / Multi-Entity Enterprise** models (where a top-level `TenantId` owns multiple legal companies and operational branches across isolated execution planes):

| Concept | Contract / Primitive | Owner / Layer | Description |
| :--- | :--- | :--- | :--- |
| **Tenant** | `ITenantInfo` / `TenantInfo` | `EricksonLopez.MultiTenancy` | Top-level customer, holding group, or subscription boundary identified by `TenantId`. |
| **TenantId** | `readonly record struct TenantId` | `EricksonLopez.MultiTenancy.Abstractions` | Strongly-typed, non-empty 128-bit `Guid` value object (`TenantId.NewId()` emits UUIDv7 via `Guid.CreateVersion7()`). |
| **Execution Plane** | `ExecutionPlane` / `IMultiPlaneContext` | `EricksonLopez.MultiTenancy.Abstractions` | Separates `Control` (platform admin), `Tenant` (human SaaS/holding user), `M2M` (service principal), and `Bootstrap` (offline Day-0 CLI/migration) execution (`Unspecified` always fails closed). |
| **Company (1:N Holding)** | `ICompanyContext` (`CompanyId`, `HasCompanyContext`) | `EricksonLopez.MultiTenancy.Abstractions` | Optional child legal entity / subsidiary (`OrganizationUnitId`) within a `TenantId`, enforced across HTTP (`MultiPlaneContextMiddleware`), background jobs (`MultiTenantJobExecutor`), Dapper (`OrganizationDapperExtensions`), and PostgreSQL RLS (`PostgreSqlOrganizationRlsExtensions`). |
| **Branch / Facility** | `IBranchContext` (`BranchId`, `AllowedBranchIds`, `AllBranchesAllowed`) | `EricksonLopez.MultiTenancy.Abstractions` | Operational location scoped strictly beneath an active `CompanyId` (`Tenant -> Company -> Branch`), validated via `IBranchScopeValidator`. |
| **Organization Context** | `IOrganizationContext` | `EricksonLopez.MultiTenancy.Abstractions` | Unified composite interface combining `ITenantContext`, `ICompanyContext`, and `IBranchContext`. |
| **User / Service Principal** | `UserId` / `ServicePrincipalId` (`ClaimsPrincipal`) | Identity Layer + `IMultiPlaneContext` | Mutually exclusive human actor (`Tenant` / `Control`) vs. machine actor (`M2M` plane prohibits `UserId`). |

> [!TIP]
> **Choosing Between 1:1 SaaS and 1:N Holding:**  
> If your SaaS product has a flat 1:1 tenant boundary, inject `ITenantContext` and leave `CompanyId` / `BranchId` unused. When building ERP, fintech, or holding-company platforms where one tenant contract spans multiple subsidiaries and branches, adopt `IMultiPlaneContext` or `IOrganizationContext` so Dapper parameters and PostgreSQL `SET LOCAL` GUCs enforce `Tenant -> Company -> Branch` isolation automatically.

---

## 2. Invariants of `TenantId`

1. **Non-Empty Validation (`ADR-004`):** Active tenant creation and parsing reject `Guid.Empty`. Calling `TenantId.Create(Guid.Empty)`, `TenantId.Parse("00000000-0000-0000-0000-000000000000")`, or `TenantId.From(Guid.Empty)` fails closed (`ArgumentException` / `FormatException` / `Result.Failure`).
2. **Value Semantics & Span Parsing:** `TenantId` implements `IEquatable<TenantId>`, `IComparable<TenantId>`, `IParsable<TenantId>`, and `ISpanParsable<TenantId>` (`TenantId.TryCreate(ReadOnlySpan<char>, out var id)`) for zero-boxing dictionary keys and zero-allocation span validation.
3. **Deterministic Formatting:** `ToString()` always formats as a lowercase 36-character hyphenated UUID (`"D"` format).
4. **JSON Serialization:** Decorated with `[JsonConverter(typeof(TenantIdJsonConverter))]` for `System.Text.Json` serialization in both JIT and Native AOT source-generated `JsonSerializerContext` pipelines.

---

## 3. Extending the Tenant Model (`ITenantInfo`)

Applications can implement `ITenantInfo` (or inherit from `TenantInfo`) to attach strongly-typed domain metadata. Custom implementations **must** implement all five `ITenantInfo` properties, including `IReadOnlyDictionary<string, string> Properties`:

```csharp
using System.Collections.Generic;
using System.Collections.ObjectModel;
using EricksonLopez.MultiTenancy;

// Register in Program.cs for strongly-typed ITenantContext<CustomTenantInfo> injection:
builder.Services.AddMultiTenancy<CustomTenantInfo>();

public sealed class CustomTenantInfo : ITenantInfo
{
    public TenantId Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? ConnectionString { get; init; }
    public bool IsActive { get; init; } = true;
    public IReadOnlyDictionary<string, string> Properties { get; init; } =
        ReadOnlyDictionary<string, string>.Empty;

    // Custom domain-specific metadata
    public string PlanTier { get; init; } = "Standard";
    public int MaxAllowedUsers { get; init; } = 100;
    public string CustomDomain { get; init; } = string.Empty;
}
```
