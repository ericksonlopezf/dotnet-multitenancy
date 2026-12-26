# MySQL & MariaDB Multi-Tenancy Guide — EricksonLopez.MultiTenancy

> **Packages:** `EricksonLopez.MultiTenancy.MySql`, `EricksonLopez.MultiTenancy.MariaDb`  
> **Driver:** `MySqlConnector` (`net10.0`)

---

## 1. Isolation Architecture & Valid Production DDL

Unlike PostgreSQL (`FORCE ROW LEVEL SECURITY`), SQL Server (`SECURITY POLICY`), or Oracle (`DBMS_RLS` VPD), **MySQL and MariaDB do not provide native table-level Row-Level Security (RLS) policies**. Furthermore, MySQL and MariaDB reject user-defined session variables directly inside `CREATE VIEW` statements:

```sql
-- ❌ INVALID in MySQL & MariaDB:
-- Fails with ERROR 1351 (HY000): View's SELECT contains a variable or parameter
CREATE VIEW v_invoices AS
SELECT * FROM invoices WHERE tenant_id = @app_tenant_id;
```

To enforce fail-closed database-tier isolation in MySQL and MariaDB, pair `EricksonLopez.MultiTenancy.MySql` / `EricksonLopez.MultiTenancy.MariaDb` session variables (`@app_tenant_id`) with **four mandatory DDL layers**:

1. **Deterministic `SQL SECURITY INVOKER` Stored Function** reading `@app_tenant_id`.
2. **Tenant-Scoped View with `WITH CASCADED CHECK OPTION`** filtering via `fn_current_tenant_id()`.
3. **`BEFORE INSERT` and `BEFORE UPDATE` Triggers** on the base table enforcing `NEW.tenant_id = fn_current_tenant_id()` and rejecting `NULL` context.
4. **Base-Table Privilege Revocation** so the runtime application database user can only access the tenant-scoped view (`v_invoices`), never the raw base table (`invoices`).

```sql
-- Step 1: Deterministic invoker-scoped function reading the connection variable
CREATE FUNCTION fn_current_tenant_id()
RETURNS CHAR(36)
DETERMINISTIC
NO SQL
SQL SECURITY INVOKER
RETURN @app_tenant_id;

-- Step 2: Updatable tenant-scoped view with CASCADED CHECK OPTION
CREATE VIEW v_invoices AS
SELECT id, tenant_id, amount, status, created_at
FROM invoices
WHERE tenant_id = fn_current_tenant_id()
WITH CASCADED CHECK OPTION;

-- Step 3: Fail-closed BEFORE INSERT / BEFORE UPDATE triggers on the base table
DELIMITER //

CREATE TRIGGER trg_invoices_before_insert
BEFORE INSERT ON invoices
FOR EACH ROW
BEGIN
    IF fn_current_tenant_id() IS NULL THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'Tenant context (@app_tenant_id) is required for INSERT.';
    END IF;
    SET NEW.tenant_id = fn_current_tenant_id();
END//

CREATE TRIGGER trg_invoices_before_update
BEFORE UPDATE ON invoices
FOR EACH ROW
BEGIN
    IF fn_current_tenant_id() IS NULL
       OR OLD.tenant_id <> fn_current_tenant_id()
       OR NEW.tenant_id <> fn_current_tenant_id() THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'Cross-tenant UPDATE is prohibited.';
    END IF;
END//

DELIMITER ;

-- Step 4: Revoke direct base-table access from the application runtime role
REVOKE SELECT, INSERT, UPDATE, DELETE ON app_db.invoices FROM 'app_runtime'@'%';
GRANT EXECUTE ON FUNCTION app_db.fn_current_tenant_id TO 'app_runtime'@'%';
GRANT SELECT, INSERT, UPDATE, DELETE ON app_db.v_invoices TO 'app_runtime'@'%';
```

---

## 2. C# Code Implementation

Always query and mutate through the tenant-scoped view (`v_invoices`) inside the transaction returned by `BeginTenantTransactionAsync`:

```csharp
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.MySql; // Or EricksonLopez.MultiTenancy.MariaDb
using MySqlConnector;

public sealed class MySqlInvoiceService
{
    private readonly MySqlConnection _connection;
    private readonly ITenantContext _tenantContext;

    public MySqlInvoiceService(MySqlConnection connection, ITenantContext tenantContext)
    {
        _connection = connection;
        _tenantContext = tenantContext;
    }

    public async Task<IReadOnlyList<Invoice>> GetInvoicesAsync(CancellationToken ct = default)
    {
        // Opens a transaction and executes SET @app_tenant_id = @Value
        await using var transaction = await _connection.BeginTenantTransactionAsync(
            _tenantContext,
            cancellationToken: ct);

        // Query the privilege-isolated view (v_invoices), NOT the raw base table
        var invoices = await _connection.QueryAsync<Invoice>(
            new CommandDefinition(
                "SELECT id, tenant_id, amount, status, created_at FROM v_invoices",
                transaction: transaction,
                cancellationToken: ct));

        await transaction.CommitAsync(ct);
        return invoices.AsList();
    }
}
```

---

## 3. Connection Scoping vs. Wrapper-Managed Pool Safety

> [!IMPORTANT]
> Unlike PostgreSQL's `SET LOCAL` (which the database engine clears automatically on `COMMIT` or `ROLLBACK`), MySQL and MariaDB `@user_var` variables are **connection-scoped** and survive `ROLLBACK` natively on a pooled physical socket.

`BeginTenantTransactionAsync` returns a `MySqlTenantSessionTransaction` (or `MariaDbTenantSessionTransaction`) wrapper around `DbTransaction`:

- When `Dispose()` or `DisposeAsync()` runs, the wrapper explicitly executes `SET @app_tenant_id = NULL;` before returning the connection to `MySqlConnector`'s pool.
- **Fail-Closed Socket Severing:** If resetting `@app_tenant_id` fails (for example, due to a broken network pipe or timeout), the transaction wrapper immediately closes and disposes the physical `DbConnection` so ADO.NET discards the socket rather than returning a tainted connection to the pool.
