# Database Dialects & Multi-Engine Support — EricksonLopez.MultiTenancy

`EricksonLopez.MultiTenancy` (`v3.0.0`) provides dedicated packages for six relational database engines on `.NET 10.0 LTS` (`net10.0`). Each dialect package references only `EricksonLopez.MultiTenancy.Abstractions` (never `EricksonLopez.MultiTenancy.Dapper`) and enforces connection-pool safety aligned with its engine's native security capabilities.

---

## 1. Engine Isolation & Scoping Comparison Matrix

It is critical to distinguish **engine-native Row-Level Security (RLS) policies** and **engine-native transaction-scoped settings** from **view + stored-function + trigger enforcement** and **wrapper-managed session cleanup**:

| Database Engine | Package | Enforcement Tier | Session Context Command | Scoping & Connection Pool Reset | Native AOT |
| :--- | :--- | :--- | :--- | :--- | :---: |
| **PostgreSQL** | `EricksonLopez.MultiTenancy.PostgreSql` | **Engine-native RLS** (`ENABLE` + `FORCE ROW LEVEL SECURITY`) | `SET LOCAL app.current_tenant_id = ...` (`set_config(..., true)`) | ✅ **Engine-native transaction scope** (PostgreSQL clears `SET LOCAL` automatically on `COMMIT` / `ROLLBACK`) | ⚠️ Partial (`EX-AOT-PARTIAL`)* |
| **SQL Server** | `EricksonLopez.MultiTenancy.SqlServer` | **Engine-native RLS** (`CREATE SECURITY POLICY` `FILTER` + `BLOCK`) | `EXEC sp_set_session_context @key=N'TenantId', @value=@id` | 🛡️ **Wrapper-reset connection scope** (`TenantSessionTransaction` resets to `NULL` on dispose; severs socket on failure) | ❌ (`SqlClient`) |
| **Oracle** | `EricksonLopez.MultiTenancy.Oracle` | **Engine-native VPD** (`DBMS_RLS.ADD_POLICY`) | `DBMS_SESSION.SET_IDENTIFIER(:id)` | 🛡️ **Wrapper-reset connection scope** (`OracleTenantSessionTransaction` runs `DBMS_SESSION.CLEAR_IDENTIFIER` on dispose; severs socket on failure) | ❌ (`ODP.NET`) |
| **MySQL** | `EricksonLopez.MultiTenancy.MySql` | **View + `SQL SECURITY INVOKER` Function + Triggers** *(no native table RLS)* | `SET @app_tenant_id = @Value` | 🛡️ **Wrapper-reset connection scope** (`MySqlTenantSessionTransaction` sets `@app_tenant_id = NULL` on dispose; severs socket on failure) | ✅ |
| **MariaDB** | `EricksonLopez.MultiTenancy.MariaDb` | **View + `SQL SECURITY INVOKER` Function + Triggers** *(no native table RLS)* | `SET @app_tenant_id = @Value` | 🛡️ **Wrapper-reset connection scope** (`MariaDbTenantSessionTransaction` sets `@app_tenant_id = NULL` on dispose; severs socket on failure) | ✅ |
| **SQLite** | `EricksonLopez.MultiTenancy.Sqlite` | **Database-Per-Tenant File** *(primary)* or **Temp Table** (`temp._current_tenant`) | `SqliteTenantConnectionFactory` / `temp._current_tenant` | ✅ **File isolation** or 🛡️ **Wrapper-reset temp table** (`SqliteTenantSessionTransaction` clears `temp._current_tenant` on dispose) | ✅ |

> [!NOTE]
> `EricksonLopez.MultiTenancy.SqlServer` and `EricksonLopez.MultiTenancy.Oracle` explicitly set `<IsAotCompatible>false</IsAotCompatible>` because upstream `Microsoft.Data.SqlClient` and `Oracle.ManagedDataAccess.Core` drivers rely on runtime reflection/dynamic code that is not trim-clean under `PublishAot=true`.
> \* `EricksonLopez.MultiTenancy.PostgreSql` provides AOT-safe `Npgsql`/ADO.NET RLS session helpers (`SetTenantRlsContextAsync`, `ApplyMultiPlaneWriteRlsAsync`, `ApplyMultiPlaneReadOnlyRlsAsync`), while `PostgreSqlTenantStore<TTenant>` depends on `Dapper` (`EX-AOT-PARTIAL`).

---

## 2. Dialect Implementations

### 1. PostgreSQL (`EricksonLopez.MultiTenancy.PostgreSql`)
- **Driver:** `Npgsql`
- **Mechanism:** Engine-native PostgreSQL Row Level Security (`ENABLE` + `FORCE ROW LEVEL SECURITY`) paired with transaction-scoped `SET LOCAL` (including 1:1 tenant, 1:N holding company/branch organization scopes, 5-plane `MultiPlaneRlsWireContext`, read-only pipelined batches, role privilege verification, and `PostgreSqlTenantStore<TTenant>`).
- **Key Methods:**
  - `connection.BeginTenantTransactionAsync(tenantContext, isolationLevel, sessionVariable, cancellationToken)`
  - `connection.SetTenantRlsContextAsync(transaction, tenantContext, sessionVariable, cancellationToken)`
  - `connection.BeginEnterpriseTransactionAsync(organizationContext, isolationLevel, options, cancellationToken)`
  - `connection.SetOrganizationRlsContextAsync(transaction, organizationContext, options, cancellationToken)`
  - `connection.ApplyMultiPlaneWriteRlsAsync(transaction, multiPlaneContext, explicitTenantId, explicitCompanyId, options, cancellationToken)`
  - `connection.ApplyMultiPlaneReadOnlyRlsAsync(transaction, multiPlaneContext, options, cancellationToken)`
- **Detailed Guide:** See [PostgreSQL RLS Guide](rls.md).

---

### 2. Microsoft SQL Server (`EricksonLopez.MultiTenancy.SqlServer`)
- **Driver:** `Microsoft.Data.SqlClient` (`IsAotCompatible=false`)
- **Mechanism:** Engine-native `SECURITY POLICY` (`FILTER` and `BLOCK` inline table-valued predicates) reading `SESSION_CONTEXT(N'TenantId')` (`DefaultTenantSessionKey = "TenantId"`), managed via `TenantSessionTransaction` deterministic disposal reset.
- **Key Methods:**
  - `connection.BeginTenantTransactionAsync(tenantContext, isolationLevel, sessionKey, readOnly, cancellationToken)`
  - `connection.SetTenantSessionContextAsync(transaction, tenantContext, sessionKey, readOnly, cancellationToken)`
- **Detailed Guide:** See [SQL Server Multi-Tenancy Guide](sqlserver.md).

---

### 3. MySQL & MariaDB (`EricksonLopez.MultiTenancy.MySql`, `EricksonLopez.MultiTenancy.MariaDb`)
- **Driver:** `MySqlConnector`
- **Mechanism:** Connection-scoped user variable (`@app_tenant_id`) exposed to views through a deterministic `SQL SECURITY INVOKER` stored function (`fn_current_tenant_id()`), enforced with `WITH CASCADED CHECK OPTION`, `BEFORE INSERT` / `BEFORE UPDATE` triggers, base-table privilege revocation, and `MySqlTenantSessionTransaction` / `MariaDbTenantSessionTransaction` cleanup.
- **Key Methods:**
  - `connection.BeginTenantTransactionAsync(tenantContext, isolationLevel, variableName, cancellationToken)`
  - `connection.SetTenantSessionVariableAsync(transaction, tenantContext, variableName, cancellationToken)`
  - `connection.ResetTenantSessionVariableAsync(transaction, variableName, cancellationToken)`
- **Detailed Guide:** See [MySQL & MariaDB Guide](mysql-mariadb.md).

---

### 4. Oracle (`EricksonLopez.MultiTenancy.Oracle`)
- **Driver:** `Oracle.ManagedDataAccess.Core` (`IsAotCompatible=false`)
- **Mechanism:** Engine-native Oracle Virtual Private Database (`DBMS_RLS`) policies reading `SYS_CONTEXT('USERENV', 'CLIENT_IDENTIFIER')`, set via `DBMS_SESSION.SET_IDENTIFIER` and cleared via `DBMS_SESSION.CLEAR_IDENTIFIER` in `OracleTenantSessionTransaction`.
- **Key Methods:**
  - `connection.BeginTenantTransactionAsync(tenantContext, isolationLevel, setClientIdProperty, cancellationToken)`
  - `connection.SetTenantVpdContextAsync(transaction, tenantContext, setClientIdProperty, cancellationToken)`
- **Detailed Guide:** See [Oracle VPD Guide](oracle.md).

---

### 5. SQLite (`EricksonLopez.MultiTenancy.Sqlite`)
- **Driver:** `Microsoft.Data.Sqlite`
- **Mechanism:** Physical Database-Per-Tenant file isolation via `SqliteTenantConnectionFactory` (`{TenantId}` and `{Name}` placeholders) or shared-file temporary table isolation (`temp._current_tenant`).
- **Key Types & Methods:**
  - `ISqliteTenantConnectionFactory` & `SqliteTenantConnectionFactory` (`CreateConnection(ITenantInfo)`, `BuildConnectionString(ITenantInfo)`)
  - `connection.BeginTenantTransactionAsync(tenantContext, isolationLevel, cancellationToken)`
  - `connection.SetTenantContextAsync(tenantContext, transaction, cancellationToken)`
  - `connection.ResetTenantContextAsync(transaction, cancellationToken)`
- **Detailed Guide:** See [SQLite Multi-Tenancy Guide](sqlite.md).
