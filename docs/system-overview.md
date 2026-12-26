# System Overview & Architectural Topology — EricksonLopez.MultiTenancy

> **Design Pattern:** Clean Architecture / Domain-Driven Design / 5-Plane & 4-Layer Defense-in-Depth  
> **Version & Platform:** `v3.0.0` — Cross-platform `.NET 10.0 LTS` (`netstandard2.0` Analyzers)  
> **Execution Profile:** Native AOT-Ready (13/15 runtime packages), Zero-Allocation `TenantId` Hot Paths  

---

## 1. High-Level Architectural Topology

The diagram below illustrates how an incoming multi-tenant HTTP request, SignalR invocation, or background job flows through all four defense-in-depth layers:

```mermaid
graph TD
    Client["HTTP Request / SignalR Hub / Background Job"] --> Strategy["Tenant & Multi-Plane Resolution"]
    
    subgraph Layer1["Layer 1: Ingress Resolution & Conflict Gate"]
        Strategy --> StrategyCheck{"Conflict & Claim Check (ADR-008)"}
        StrategyCheck -->|"Single Verified Tenant"| StoreLookup["ITenantStore Lookup & IsActive Gate"]
        StrategyCheck -->|"Disagreeing Strategies"| Conflict["409 Conflict / TenantResolutionConflictException"]
        StrategyCheck -->|"Claim vs Header/Route Spoof"| Spoof["403 Forbidden"]
    end
    
    subgraph Layer2["Layer 2: Scoped DI, Caching & Application"]
        StoreLookup --> Accessor["ScopedTenantContextAccessor (Write-Once)"]
        Accessor --> Cache["TenantDistributedCacheDecorator (t:{tenantId:N}:{key})"]
        Accessor --> AppService["Application Handler / Domain Service"]
        AppService --> Repository["Tenant-Aware Repository"]
    end
    
    subgraph Layer3["Layer 3: Explicit Parameters & Transaction Session"]
        Repository --> DapperParam["Dapper CreateTenantParameters / WithOrganization"]
        DapperParam --> SessionContext["SET LOCAL app.current_tenant_id / Wrapper-Reset Session"]
        SessionContext --> RelationalDB[("PostgreSQL / SQL Server / Oracle / MySQL / MariaDB / SQLite")]
    end
    
    subgraph Layer4["Layer 4: Database Engine Enforcement"]
        RelationalDB --> RLS["FORCE RLS / Security Policy / VPD / Invoker Views + Triggers"]
        RLS --> TableData[("Physically Isolated Tenant Rows")]
    end
```

---

## 2. Component Interaction & Flow

### Phase A: Request Ingress, Precedence & Conflict Detection
1. An incoming HTTP request enters `TenantResolutionMiddleware` (and optionally `MultiPlaneContextMiddleware` for 5-Plane `Control` / `Tenant` / `M2M` validation).
2. All registered strategies (`Claim`, `InternalGatewayHeader`, `HostName`, `Route`, `BasePath`, `Header`) evaluate the request without short-circuiting.
3. If two or more strategies resolve distinct non-empty `TenantId` values, the request fails closed immediately with **`TenantResolutionConflictException`** or **`HTTP 409 Conflict`** RFC Problem Details (`ADR-008`). If an authenticated principal's claim disagrees with a resolved tenant or untrusted header, the request fails closed with **`HTTP 403 Forbidden`**.

### Phase B: Scoped Context & Distributed Cache Binding
1. The resolved tenant metadata is loaded from `ITenantStore` (returning `HTTP 404 Not Found` on store miss when `FailOnStoreMiss = true`, or `HTTP 403 Forbidden` when inactive).
2. `ScopedTenantContextAccessor` atomically binds the immutable `ITenantContext` once for the request's `IServiceScope`.
3. Any `IDistributedCache` operation decorated by `EricksonLopez.MultiTenancy.Caching` (`AddTenantDistributedCache()`) automatically prefixes keys with `t:{tenantId:N}:`.
4. Roslyn Analyzers `ELMT001` and `ELMT002` verify at compile time that no `static` fields, singletons, or hosted workers capture scoped tenant state.

### Phase C: Explicit SQL Parameterization & Session Context
1. The repository opens an isolated transaction via `BeginTenantTransactionAsync(tenantContext)` (or `BeginOrganizationTransactionAsync` / `ApplyMultiPlaneRlsContextAsync`).
2. Dapper queries bind explicit `@TenantId` (and optional `@CompanyId` / `@BranchId`) parameters, verified at compile time by Roslyn Analyzer `ELMT003`, while `ELMT004` ensures connection strings never connect as RLS-bypassing database superusers (`postgres`, `sa`, `root`, `sys`).

### Phase D: Database Kernel Enforcement & Pool Cleanup
1. The database engine enforces row isolation (`PostgreSQL` `FORCE ROW LEVEL SECURITY`, `SQL Server` `SECURITY POLICY`, `Oracle` `DBMS_RLS` VPD, `MySQL`/`MariaDB` invoker-function views + triggers, or `SQLite` per-tenant database files).
2. Upon transaction completion or disposal, PostgreSQL clears `SET LOCAL` automatically, while `SqlServer`, `Oracle`, `MySql`, `MariaDb`, and `Sqlite` transaction wrappers deterministically reset session state (severing the physical connection if reset fails) before returning the socket to the ADO.NET pool (`ADR-009`).
