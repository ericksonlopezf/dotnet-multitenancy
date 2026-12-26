# ELMT004: Do Not Use Database Superuser Accounts in Multi-Tenant Connection Strings

| Property | Value |
|---|---|
| **Rule ID** | `ELMT004` |
| **Category** | `Security` |
| **Severity** | `Warning` |
| **Enabled by Default** | `true` |
| **CodeFix Available** | `false` (Provision least-privilege database role & externalize secrets) |
| **Applies to** | Connection string literals, raw strings, interpolated strings, constant concatenations, and URI connection strings authenticating as privileged/superuser accounts (`postgres`, `sa`, `root`, `sys`, `system`) |

---

## Rule Description

Database-tier tenant isolation (Layer 4 of Defense-in-Depth) depends on the runtime application connecting as a **least-privilege role** subject to engine enforcement:
- **PostgreSQL:** `postgres` (and any role with `SUPERUSER` or `BYPASSRLS`) bypasses all `CREATE POLICY` Row-Level Security predicates.
- **Microsoft SQL Server:** `sa` (`sysadmin`) and `dbo` principals can alter or bypass `SECURITY POLICY` predicates.
- **Oracle Database:** `SYS` and `SYSTEM` (`SYSDBA` / `EXEMPT ACCESS POLICY`) bypass `DBMS_RLS` Virtual Private Database (VPD) policies completely.
- **MySQL & MariaDB:** `root` and administrative accounts bypass view-only `GRANT`/`REVOKE` base-table privilege isolation.

`ELMT004` inspects C# connection strings at compile time across:
- Standard and raw string literals (`"Host=...;User Id=postgres;..."`, `"""..."""`)
- **Interpolated strings** (`$"Host={host};Database=app;User Id=postgres;Password={pwd}"`)
- **Constant concatenations** (`"Host=localhost;Database=app;" + "User Id=sa;Password=..."`)
- Key/value variations with optional whitespace and quotes (`User Id = 'sa'`, `Username="root"`, `UID=postgres`, `User Name=sys`, `User=system`)
- **URI connection strings** (`postgres://postgres:secret@db.internal/app`, `postgresql://...`, `mysql://root@...`)

---

## Violation Examples

```csharp
public static class DatabaseConfiguration
{
    // Violation ELMT004: PostgreSQL superuser 'postgres' bypasses RLS
    public const string PostgresConn =
        "Host=localhost;Database=billing;User Id=postgres;Password=ChangeMe;";

    // Violation ELMT004: Interpolated connection string with quoted 'sa' login
    public static string BuildSqlServerConn(string host, string pwd) =>
        $"Server={host};Database=billing;User Id = 'sa';Password={pwd};";

    // Violation ELMT004: Oracle 'SYS' / 'SYSTEM' bypasses DBMS_RLS VPD policies
    public const string OracleConn =
        "Data Source=ora-prod:1521/FREEPDB1;User Id=SYSTEM;Password=ChangeMe;";

    // Violation ELMT004: Concatenated or URI superuser connection string
    public const string MySqlUri = "mysql://root:ChangeMe@localhost:3306/billing";
}
```

**Compiler Diagnostic:**
> `warning ELMT004: Connection string contains superuser credential 'postgres', which bypasses multi-tenant Row-Level Security isolation`

---

## Compliant Example (Least-Privilege Runtime Role)

```csharp
public static class DatabaseConfiguration
{
    // Compliant: Dedicated least-privilege runtime role bound by RLS / VPD / View grants (loaded from secret store in production)
    public static string BuildPostgresConn(string host, string password) =>
        $"Host={host};Database=billing;Username=app_tenant_runtime;Password={password};";
}
```

### Database Least-Privilege Provisioning Checklist

```sql
-- PostgreSQL: Non-superuser, non-table-owner role with explicit NOBYPASSRLS
CREATE ROLE app_tenant_runtime WITH LOGIN PASSWORD '...' NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;
ALTER TABLE invoices ENABLE ROW LEVEL SECURITY;
ALTER TABLE invoices FORCE ROW LEVEL SECURITY;

-- Oracle: Ensure runtime user does NOT hold EXEMPT ACCESS POLICY or SYSDBA
CREATE USER app_tenant_runtime IDENTIFIED BY "...";
GRANT CREATE SESSION TO app_tenant_runtime;
-- Attach DBMS_RLS policies to schema tables

-- MySQL / MariaDB: Grant access ONLY to tenant-scoped views + invoker function, revoke base tables
REVOKE SELECT, INSERT, UPDATE, DELETE ON billing.invoices FROM 'app_tenant_runtime'@'%';
GRANT EXECUTE ON FUNCTION billing.fn_current_tenant_id TO 'app_tenant_runtime'@'%';
GRANT SELECT, INSERT, UPDATE, DELETE ON billing.v_invoices TO 'app_tenant_runtime'@'%';
```

*(At runtime in PostgreSQL, you can also assert role safety at startup using `PostgreSqlRolePrivilegeVerifier` in `EricksonLopez.MultiTenancy.PostgreSql`.)*

---

## Remediation Strategy

1. **Provision a Dedicated Runtime Role:** Never reuse migration/admin credentials (`postgres`, `sa`, `root`, `sys`, `system`) for runtime application traffic.
2. **Verify `NOBYPASSRLS` & Non-Exemption:** Ensure runtime roles lack `SUPERUSER`, `BYPASSRLS`, `sysadmin`, and `EXEMPT ACCESS POLICY`.
3. **Externalize Secrets:** Store connection strings and credentials in secret managers or environment configuration rather than source literals.
