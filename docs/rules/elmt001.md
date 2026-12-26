# ELMT001: Do Not Store Tenant Context in Static Fields or Properties

| Property | Value |
|---|---|
| **Rule ID** | `ELMT001` |
| **Category** | `MultiTenancy.Safety` |
| **Severity** | `Warning` |
| **Enabled by Default** | `true` |
| **CodeFix Available** | `true` (`Remove 'static' modifier`) |
| **Applies to** | `static` fields and `static` properties storing `ITenantContext`, `ITenantContext<T>`, `ITenantContextAccessor`, `ITenantInfo`, `IMultiPlaneContext`, `ICompanyContext`, `IBranchContext`, `IOrganizationContext`, or custom implementations |

---

## Rule Description

In multi-tenant applications, tenant and execution-plane contexts are strictly scoped to a single HTTP request, SignalR hub invocation, or isolated background job scope.

Declaring a `static` field or `static` property holding `ITenantContext`, `ITenantContextAccessor`, `ITenantInfo`, `IMultiPlaneContext`, `ICompanyContext`, `IBranchContext`, `IOrganizationContext` (or any concrete/custom type implementing those contracts) shares mutable or request-bound tenant state across all concurrent threads in the process, causing severe cross-tenant data leakage.

*(Note: Immutable compile-time/startup `static readonly TenantId` seed identifiers and built-in empty sentinels such as `TenantContext.Empty` and `MultiPlaneExecutionContext.Empty`, as well as thread-safe registries keyed by `TenantId` or `ITenantStore<TTenant>`, are distinct from holding active scoped tenant context in static state.)*

---

## Violation Examples

```csharp
using EricksonLopez.MultiTenancy;

public class OrderProcessingService
{
    // Violation ELMT001: Static field leaks scoped tenant context across requests
    private static ITenantContext? _currentContext;

    // Violation ELMT001: Static property leaks multi-plane / holding context across requests
    public static IMultiPlaneContext? CurrentPlane { get; set; }
}
```

**Compiler Diagnostic:**
> `warning ELMT001: Member '_currentContext' is static and stores tenant context type 'ITenantContext', which can cause cross-tenant context leakage`

---

## Compliant Example (Scoped Dependency Injection)

```csharp
using System;
using EricksonLopez.MultiTenancy;

public sealed class OrderProcessingService
{
    private readonly ITenantContext _tenantContext;

    public OrderProcessingService(ITenantContext tenantContext)
    {
        _tenantContext = tenantContext ?? throw new ArgumentNullException(nameof(tenantContext));
    }

    public void Process(Order order)
    {
        // Always access RequiredTenant.Id (validates resolved & IsActive == true)
        TenantId currentTenantId = _tenantContext.RequiredTenant.Id;
        Guid rawTenantGuid = currentTenantId.Value;

        // Process order strictly within the scoped tenant boundary...
    }
}
```

---

## Remediation Strategy

1. **Apply the built-in Roslyn CodeFix** (`Remove 'static' modifier`) or manually remove `static` from the field or property.
2. Register the consuming service with **Scoped** lifetime (`services.AddScoped<OrderProcessingService>()`).
3. Inject `ITenantContext` (or `IMultiPlaneContext` / `IOrganizationContext`) via constructor injection and read `_tenantContext.RequiredTenant.Id`.
