# ELMT003: Dapper Query Executed Without Tenant Parameter

| Property | Value |
|---|---|
| **Rule ID** | `ELMT003` |
| **Category** | `MultiTenancy.Security` |
| **Severity** | `Warning` |
| **Enabled by Default** | `true` |
| **CodeFix Available** | `true` (Add tenant parameter / `CreateTenantParameters()` / `.WithTenant(...)`) |
| **Applies to** | Dapper invocations (`Query*`, `QuerySingleOrDefault*`, `QueryFirst*`, `QueryMultiple*`, `QueryUnbufferedAsync`, `Execute*`, static `SqlMapper.*`, and `CommandDefinition`) in classes referencing tenant, organization, or multi-plane contexts |

---

## Rule Description

In `EricksonLopez.MultiTenancy`'s 4-Layer Defense-in-Depth architecture, repositories and handlers holding an active `ITenantContext`, `IMultiPlaneContext`, `IOrganizationContext`, `ICompanyContext`, or `IBranchContext` must explicitly bind tenant/organization parameters on every Dapper command (Layer 1).

Executing Dapper methods without parameters — or with an anonymous object / `DynamicParameters` bag that omits `@TenantId` (or a configured tenant parameter helper) — triggers `ELMT003` at compile time.

`ELMT003` recognizes all first-class `EricksonLopez.MultiTenancy.Dapper` helpers:
- **1:1 Tenant:** `CreateTenantParameters()`, `WithTenant(...)`
- **1:N Holding / Organization:** `CreateOrganizationParameters()`, `WithOrganization(...)`, `CreateCompanyParameters()`, `WithCompany(...)`, `WithRequiredCompany(...)`, `WithBranch(...)`
- **5-Plane Execution:** `CreateMultiPlaneParameters()`, `WithMultiPlaneContext(...)`

---

## Violation Example

```csharp
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public sealed class OrderRepository
{
    private readonly IDbConnection _connection;
    private readonly ITenantContext _tenantContext;

    public OrderRepository(IDbConnection connection, ITenantContext tenantContext)
    {
        _connection = connection;
        _tenantContext = tenantContext;
    }

    public async Task<IEnumerable<Order>> GetPendingOrdersAsync()
    {
        // Violation ELMT003: Dapper query omits tenant parameter in a tenant-aware repository
        return await _connection.QueryAsync<Order>(
            "SELECT * FROM orders WHERE status = @Status",
            new { Status = "Pending" });
    }
}
```

---

## Compliant Examples

### Option A: `CreateTenantParameters()` / `.WithTenant(_tenantContext)`

```csharp
using Dapper;
using EricksonLopez.MultiTenancy.Dapper;

public async Task<IEnumerable<Order>> GetPendingOrdersAsync()
{
    var parameters = new DynamicParameters();
    parameters.Add("Status", "Pending");

    return await _connection.QueryAsync<Order>(
        "SELECT * FROM orders WHERE tenant_id = @TenantId AND status = @Status",
        parameters.WithTenant(_tenantContext));
}
```

### Option B: Explicit Anonymous Object With `RequiredTenant.Id.Value`

> [!IMPORTANT]
> When passing an anonymous object directly to Dapper, unwrap the `Guid` via `_tenantContext.RequiredTenant.Id.Value` (both validating active tenant resolution and passing a primitive `Guid` understood natively by ADO.NET / Dapper):

```csharp
public async Task<Order?> GetOrderByIdAsync(Guid orderId)
{
    return await _connection.QuerySingleOrDefaultAsync<Order>(
        "SELECT * FROM orders WHERE id = @OrderId AND tenant_id = @TenantId",
        new
        {
            OrderId = orderId,
            TenantId = _tenantContext.RequiredTenant.Id.Value
        });
}
```

### Option C: 1:N Organization & Multi-Plane Helpers

```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public async Task<IEnumerable<Order>> GetCompanyOrdersAsync(IMultiPlaneContext multiPlaneContext)
{
    var parameters = multiPlaneContext.CreateMultiPlaneParameters();
    return await _connection.QueryAsync<Order>(
        "SELECT * FROM orders WHERE tenant_id = @TenantId AND company_id = @CompanyId",
        parameters);
}
```

---

## Customizing Accepted Parameter Names via `.editorconfig`

By default, `ELMT003` recognizes common tenant parameter identifiers (`TenantId`, `tenant_id`, `tenantId`). If your legacy schema uses custom SQL parameter names (for example, `@SubscriberUuid` or `@CustomerOrgId`), configure `dotnet_diagnostic.ELMT003.tenant_parameter_names` in your `.editorconfig` (matched case-insensitively):

```ini
[*.cs]
dotnet_diagnostic.ELMT003.severity = warning
dotnet_diagnostic.ELMT003.tenant_parameter_names = TenantId, tenant_id, SubscriberUuid, CustomerOrgId
```

---

## Remediation Strategy

1. Prefer `_tenantContext.CreateTenantParameters()` or `dynamicParameters.WithTenant(_tenantContext)` (or `WithOrganization` / `CreateMultiPlaneParameters` for 1:N & 5-Plane models).
2. When using anonymous objects, pass `TenantId = _tenantContext.RequiredTenant.Id.Value`.
3. Configure `dotnet_diagnostic.ELMT003.tenant_parameter_names` in `.editorconfig` when integrating against custom column/parameter naming conventions.
