# Troubleshooting Guide — EricksonLopez.MultiTenancy

This guide provides diagnostics and solutions for common configuration errors, resolution conflicts, and database isolation issues.

---

## 1. Resolution & Lifecycle Exceptions

### A. `TenantResolutionConflictException` (`HTTP 409 Conflict`)
- **Symptom:** `TenantResolutionConflictException` thrown (or **HTTP 409 Conflict** Problem Details returned when `WriteProblemDetailsOnConflict = true`) indicating a resolution conflict between strategies.
- **Root Cause:** Two or more configured strategies resolved differing non-empty `TenantId` values during the same request (e.g., JWT claims resolved Tenant A, while a route or header resolved Tenant B).
- **Fix (ADR-008):** Ensure clients do not supply contradictory headers or route identifiers alongside authenticated claims.

---

### B. `InvalidOperationException: ITenantContextAccessor has already been set`
- **Symptom:** Exception thrown when setting `tenantContextAccessor.TenantContext = ...`.
- **Root Cause:** Attempting to re-assign or mutate tenant context within an active request scope. `ScopedTenantContextAccessor` is write-once per scope.
- **Fix:** Do not re-assign tenant context. If running a background operation for a different tenant, create a new DI scope via `ITenantScopeFactory.CreateScope(targetTenant)`.

---

### C. `TenantNotFoundException` or `TenantInactiveException`
- **Symptom:** `HTTP 401 Unauthorized` (unresolved on `RequireTenant = true` or `.RequireTenant()`), `HTTP 403 Forbidden` (`Tenant.Inactive` when `IsActive == false`), or `HTTP 404 Not Found` (`Tenant.NotFound` when `FailOnStoreMiss = true`) returned on protected endpoints.
- **Root Cause:** No tenant identifier was resolved, the resolved tenant identifier does not exist in `ITenantStore`, or `tenant.IsActive` is `false`.
- **Fix:** Verify tenant resolution strategies, confirm the tenant record exists in `ITenantStore`, and ensure `tenant.IsActive` is set to `true`.

---

## 2. Roslyn Analyzer Diagnostics (`ELMT001`–`ELMT004`)

### `ELMT001`: Static `TenantContext` Field or Property
- **Warning:** `ELMT001: Member '...' is static and stores tenant context type '...', which can cause cross-tenant context leakage`
- **Fix:** Remove `static` (via the built-in CodeFix) and use scoped constructor dependency injection.

### `ELMT002`: Captive `TenantContext` in Singleton or Hosted Worker
- **Warning:** `ELMT002: Scoped tenant context referenced inside a Singleton, Cache, or IHostedService/BackgroundService.`
- **Fix:** Change the service lifetime to `Scoped`, pass `TenantId` at the method boundary, or inject `ITenantScopeFactory` / `IMultiTenantJobExecutor` in background workers.

### `ELMT003`: Dapper Query Without Tenant Parameter
- **Warning:** `ELMT003: Dapper query executed without tenant parameter helper.`
- **Fix:** Use `tenantContext.CreateTenantParameters()`, `parameters.WithTenant(tenantContext)`, `WithOrganization(...)`, or `CreateMultiPlaneParameters()`.

### `ELMT004`: Superuser Database Connection String
- **Warning:** `ELMT004: Connection string contains superuser credential ('postgres', 'sa', 'root', 'sys', 'system'), which bypasses multi-tenant Row-Level Security isolation.`
- **Fix:** Provision a least-privilege runtime database role (`NOBYPASSRLS`) and externalize connection secrets.

---

## 3. Database Isolation Issues

### PostgreSQL Query Returns 0 Rows Unexpectedly
- **Symptom:** Query executes successfully but returns no rows even when data exists in the table.
- **Root Cause:** PostgreSQL RLS is enabled, but `SET LOCAL app.current_tenant_id` was not executed, causing `current_setting('app.current_tenant_id', true)` to return `NULL`.
- **Fix:** Ensure queries execute within `connection.BeginTenantTransactionAsync(tenantContext)` referencing the active transaction wrapper.

### PostgreSQL RLS Bypassed
- **Symptom:** Queries return data belonging to other tenants.
- **Root Cause:** Application connection string connects using a PostgreSQL superuser role (e.g. `postgres`).
- **Fix:** Connect using an unprivileged application user (e.g. `app_user`) and ensure tables execute `ALTER TABLE ... FORCE ROW LEVEL SECURITY`.
