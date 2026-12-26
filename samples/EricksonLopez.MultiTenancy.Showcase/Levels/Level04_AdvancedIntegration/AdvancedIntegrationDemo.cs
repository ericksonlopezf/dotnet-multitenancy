// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.Dapper;
using EricksonLopez.MultiTenancy.MariaDb;
using EricksonLopez.MultiTenancy.MySql;
using EricksonLopez.MultiTenancy.Oracle;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Sqlite;
using EricksonLopez.MultiTenancy.SqlServer;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level04_AdvancedIntegration;

public static class AdvancedIntegrationDemo
{
    public static void ConfigurePostgreSqlTenantStore(IServiceCollection services, string connectionString)
    {
        services.AddPostgreSqlTenantStore(options =>
        {
            options.ConnectionString = connectionString;
            options.Schema = "public";
            options.TableName = "tenants";
            options.IdColumn = "id";
            options.NameColumn = "name";
            options.ConnectionStringColumn = "connection_string";
            options.IsActiveColumn = "is_active";
            options.PropertiesColumn = "properties";
        });
    }

    public static void ConfigureMultiPlanePipeline(IServiceCollection services)
    {
        services.AddMultiTenancy();
        services.AddMultiPlaneExecutionContext();
        services.AddMultiPlaneAspNetCore(opts =>
        {
            opts.RequireCompanyInTenantPlane = false;
            opts.RequireCompanyInM2MPlane = false;
            opts.RejectInvalidPlaneOnAuthenticatedRequests = true;
            opts.RejectMismatchedPinnedBranchHeader = true;
            opts.ValidateTenantActiveInStore = true;
            opts.BranchHeaderName = "X-Branch-ID";
            opts.PlaneClaimType = "plane";
            opts.TenantClaimType = "tenant_id";
            opts.CompanyClaimType = "company_id";
            opts.BranchClaimType = "branch_id";
            opts.ServicePrincipalClaimType = "sp_id";
        });
        services.AddMultiTenantSignalR();
    }

    public static void MapMultiPlaneEndpoints(WebApplication app)
    {
        var controlGroup = app.MapGroup("/api/control-plane")
            .RequireExecutionPlane(ExecutionPlane.Control);
        controlGroup.MapGet("/status", () => Results.Ok(new { Plane = "CONTROL" }));

        app.MapGet("/api/tenant-plane/ping", [RequireExecutionPlane(ExecutionPlane.Tenant, ExecutionPlane.M2M)] (IMultiPlaneContext ctx) =>
            Results.Ok(new { Plane = ctx.Plane.ToWireCode(), Tenant = ctx.TenantId.ToString() }))
            .RequireExecutionPlane(ExecutionPlane.Tenant, ExecutionPlane.M2M);
    }

    public static async Task ExecutePostgreSqlRlsWorkflowAsync(DbConnection connection, ITenantContext tenantContext, CancellationToken ct = default)
    {
        Console.WriteLine("--- Executing PostgreSQL RLS Transaction Workflow ---");

        await using var transaction = await PostgreSqlRlsExtensions.BeginTenantTransactionAsync(
            connection,
            tenantContext,
            IsolationLevel.ReadCommitted,
            PostgreSqlRlsExtensions.DefaultTenantSessionVariable,
            ct);

        _ = await connection.QueryAsync<Invoice>(
            new CommandDefinition("SELECT * FROM invoices WHERE tenant_id = @TenantId", tenantContext.CreateTenantParameters(), transaction: transaction, cancellationToken: ct));

        await PostgreSqlRlsExtensions.SetCompanyRlsContextAsync(connection, Guid.NewGuid(), isLocal: true, transaction: transaction, cancellationToken: ct);
        await PostgreSqlRlsExtensions.SetScopedSessionContextAsync(connection, tenantContext.RequiredTenant.Id.ToString(), Guid.NewGuid().ToString(), "sess-1", isLocal: true, transaction: transaction, cancellationToken: ct);

        await transaction.CommitAsync(ct);

        // PostgreSqlTenantSessionContext (IPostgreSqlTenantSessionContext)
        IPostgreSqlTenantSessionContext sessionCtx = new PostgreSqlTenantSessionContext();
        await sessionCtx.SetSessionContextAsync(connection, tenantContext.RequiredTenant.Id.Value, Guid.NewGuid(), isLocal: false, cancellationToken: ct);
        await sessionCtx.ResetSessionContextAsync(connection, isLocal: false, cancellationToken: ct);
    }

    public static async Task ExecuteMultiPlaneAndUnifiedRlsWorkflowAsync(CancellationToken ct = default)
    {
        Console.WriteLine("--- Executing 5-Plane & Unified PostgreSQL RLS + Pipelined Read-Only Batches ---");

        var acmeId = SeedTenants.AcmeId;
        var companyId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var mpContext = MultiPlaneExecutionContext.ForHoldingCompany(acmeId, companyId, userId, branchId);
        var branchCtx = new ShowcaseBranchContext(branchId, [branchId], allBranchesAllowed: false);
        var orgCtx = new ShowcaseOrganizationContext(SeedTenants.CreateAcme(), companyId, branchId, [branchId]);

        var rlsOpts = new PostgreSqlMultiPlaneRlsOptions
        {
            FailClosedOnUnspecifiedPlane = true,
            RejectContaminatedControlPlane = true,
            RequireCompanyInTenantPlane = true,
            RequireCompanyInM2MPlane = true,
            RequireTenantInTenantPlane = true,
            StatementTimeout = TimeSpan.FromSeconds(5),
            LockTimeout = TimeSpan.FromSeconds(2)
        };

        var wire = MultiPlaneRlsWireContext.Resolve(mpContext, options: rlsOpts);
        Console.WriteLine($"Resolved Wire Context: Plane={wire.Plane}, Tenant={wire.TenantId}, Company={wire.CompanyId}");

        using var fakeConn = new FakeDbConnection();
        fakeConn.Open();

        // 1. Multi-plane write & read-only transactions + explicit Apply helpers
        await using (var writeTx = await fakeConn.BeginMultiPlaneWriteTransactionAsync(mpContext, IsolationLevel.ReadCommitted, rlsOpts, ct))
        {
            await fakeConn.ApplyMultiPlaneWriteRlsAsync(writeTx, mpContext, options: rlsOpts, cancellationToken: ct);
            await fakeConn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(writeTx, mpContext, branchCtx, options: rlsOpts, cancellationToken: ct);
            await fakeConn.SetOrganizationRlsContextBatchAsync(writeTx, orgCtx, cancellationToken: ct);
            await writeTx.CommitAsync(ct);
        }

        await using (var roTx = await fakeConn.BeginMultiPlaneReadOnlyTransactionAsync(mpContext, IsolationLevel.ReadCommitted, rlsOpts, ct))
        {
            await fakeConn.ApplyMultiPlaneReadOnlyRlsAsync(roTx, mpContext, rlsOpts, ct);
            await fakeConn.ApplyUnifiedMultiPlaneAndOrgReadOnlyRlsAsync(roTx, mpContext, branchCtx, rlsOpts, cancellationToken: ct);
            await roTx.CommitAsync(ct);
        }

        // 2. ExecuteInMultiPlaneReadOnlyTransactionAsync
        var executedCount = await fakeConn.ExecuteInMultiPlaneReadOnlyTransactionAsync(
            mpContext,
            async (conn, tx, token) =>
            {
                await conn.ApplyMultiPlaneReadOnlyRlsAsync(tx, mpContext, rlsOpts, token);
                return 1;
            },
            IsolationLevel.ReadCommitted,
            rlsOpts,
            ct);

        // 3. Pipelined Read-Only Dapper Queries & Streaming using multi-result FakeDbDataReader
        var sampleInvoiceId = Guid.NewGuid();
        var invoiceCols = new[] { "Id", "TenantId", "InvoiceNumber", "Amount", "IssuedAtUtc", "Status" };
        var invoiceRow = new object?[] { sampleInvoiceId, acmeId, "INV-R01", 199.50m, DateTime.UtcNow, "Paid" };

        fakeConn.DataReaderFactory = cmd =>
        {
            if (cmd.CommandText.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase))
            {
                return new MultiResultReader(
                [
                    (["rls"], [["ok"]]),
                    (["TotalCount"], [[1L]]),
                    (invoiceCols, [invoiceRow])
                ]);
            }

            if (cmd.CommandText.Contains("BEGIN ISOLATION LEVEL", StringComparison.OrdinalIgnoreCase))
            {
                return new MultiResultReader(
                [
                    (["rls"], [["ok"]]),
                    (invoiceCols, [invoiceRow])
                ]);
            }

            return new FakeDbDataReader(invoiceCols, [invoiceRow]);
        };

        var queryCmd = new CommandDefinition("SELECT id, tenant_id, invoice_number, amount, issued_at_utc, status FROM invoices", cancellationToken: ct);
        var listRows = await fakeConn.QueryMultiPlaneReadOnlyAsync<Invoice>(mpContext, queryCmd, rlsOpts);
        var singleRow = await fakeConn.QuerySingleMultiPlaneReadOnlyAsync<Invoice>(mpContext, queryCmd, rlsOpts);
        var singleOrDef = await fakeConn.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<Invoice>(mpContext, queryCmd, rlsOpts);
        var firstOrDef = await fakeConn.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<Invoice>(mpContext, queryCmd, rlsOpts);
        var scalarVal = await fakeConn.ExecuteScalarMultiPlaneReadOnlyAsync<Guid>(mpContext, queryCmd, rlsOpts);
        var pageResult = await fakeConn.QueryPageMultiPlaneReadOnlyAsync<Invoice>(
            mpContext,
            "SELECT COUNT(*) FROM invoices",
            "SELECT id, tenant_id, invoice_number, amount, issued_at_utc, status FROM invoices",
            options: rlsOpts,
            cancellationToken: ct);

        var streamedCount = 0;
        await foreach (var _ in fakeConn.StreamMultiPlaneReadOnlyAsync<Invoice>(mpContext, queryCmd, rlsOpts, ct))
        {
            streamedCount++;
        }

        // 4. NpgsqlConnection CreateMultiPlaneReadOnlyBatch (all 4 overloads, zero socket I/O)
        await using var npgsqlConn = new NpgsqlConnection("Host=localhost;Database=showcase;Username=app_user;Password=showcase_demo_placeholder");
        using var b1 = npgsqlConn.CreateMultiPlaneReadOnlyBatch(mpContext, "SELECT 1", p => p.AddWithValue("x", 1), rlsOpts);
        using var b2 = npgsqlConn.CreateMultiPlaneReadOnlyBatch(mpContext, "SELECT 1", IsolationLevel.RepeatableRead, null, rlsOpts);
        using var b3 = npgsqlConn.CreateMultiPlaneReadOnlyBatch(mpContext, [new NpgsqlBatchCommand("SELECT 1")], rlsOpts);
        using var b4 = npgsqlConn.CreateMultiPlaneReadOnlyBatch(mpContext, [new NpgsqlBatchCommand("SELECT 1")], IsolationLevel.Serializable, rlsOpts);

        // Exercise ExecuteMultiPlaneReadOnlyBatchAsync with pre-cancelled token (0 network hang)
        using var preCancelled = new CancellationTokenSource();
        await preCancelled.CancelAsync();
        try
        {
            _ = await npgsqlConn.ExecuteMultiPlaneReadOnlyBatchAsync(
                mpContext,
                "SELECT 1",
                (_, _) => Task.FromResult(1),
                options: rlsOpts,
                cancellationToken: preCancelled.Token);
        }
        catch (OperationCanceledException)
        {
            // Expected offline cancellation without opening TCP socket
        }

        // 5. Role Privilege Verifier & Strict RLS Catalog Diagnostics
        var validConnRes = PostgreSqlRolePrivilegeVerifier.VerifyConnectionString("Host=localhost;Database=showcase;Username=app_user");
        var roleAuditOpts = new PostgreSqlRolePrivilegeOptions
        {
            CommandTimeoutSeconds = 5,
            RequiredRoleMembership = "app_runtime_group"
        };

        using var diagConn = new FakeDbConnection();
        diagConn.Open();
        diagConn.DataReaderFactory = cmd =>
        {
            if (cmd.CommandText.Contains("AS RoleName", StringComparison.OrdinalIgnoreCase))
            {
                return new FakeDbDataReader(
                    ["RoleName", "IsSuperuser", "HasBypassRls"],
                    [["app_user", false, false]]);
            }

            if (cmd.CommandText.Contains("pg_roles", StringComparison.OrdinalIgnoreCase))
            {
                return new FakeDbDataReader(
                    ["rolsuper", "rolbypassrls", "current_user", "is_member", "session_user", "owns_unforced_tables"],
                    [[false, false, "app_user", true, "app_user", false]]);
            }

            return new FakeDbDataReader(
                ["SchemaName", "TableName", "HasRlsEnabled", "HasForceRlsEnabled", "HasRestrictivePolicy"],
                [["public", "invoices", true, true, true]]);
        };

        var roleReport = await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(diagConn, roleAuditOpts, ct);
        var ensuredReport = await PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync(diagConn, roleAuditOpts, ct);
        await diagConn.VerifyLeastPrivilegeRuntimeRoleAsync(ct);

        var auditOpts = new PostgreSqlRlsCatalogAuditOptions
        {
            RequireForceRls = true,
            RequireRestrictivePolicy = true,
            ExcludedSchemas = ["pg_catalog", "information_schema"]
        };
        var strictResult = await PostgreSqlRlsDiagnostics.VerifyStrictRlsCatalogAsync(diagConn, auditOpts, ct);
        await PostgreSqlRlsDiagnostics.EnsureStrictRlsCatalogAsync(diagConn, auditOpts, ct);

        Console.WriteLine($"Multi-Plane RLS verified: Executed={executedCount}, Rows={listRows.Count}, PageTotal={pageResult.TotalCount}, Streamed={streamedCount}, Role={ensuredReport.CurrentRole}, CatalogOk={strictResult.IsSuccess}, ConnCheck={validConnRes.IsSuccess}, Single={singleRow.InvoiceNumber}, SingleOrDef={singleOrDef?.InvoiceNumber}, First={firstOrDef?.InvoiceNumber}, Scalar={scalarVal}");

        // 6. SignalR Tenant & Holding Isolation + Hub Filter
        var tGroup = SignalRTenantIsolation.TenantGroup(acmeId);
        var cGroup = SignalRTenantIsolation.CompanyGroup(companyId);
        var cbGroup = SignalRTenantIsolation.CompanyBranchGroup(companyId, branchId);
        var uGroup = SignalRTenantIsolation.UserGroup(userId);
        var tuGroup = SignalRTenantIsolation.TenantUserGroup(acmeId, userId);
        var tcGroup = SignalRTenantIsolation.TenantCompanyGroup(acmeId, companyId);
        var tcbGroup = SignalRTenantIsolation.TenantCompanyBranchGroup(acmeId, companyId, branchId);

        var syncSignalRCheck = SignalRTenantIsolation.ValidateHubCallerScope(mpContext, requireCompany: true, requestedBranchId: branchId);
        var asyncSignalRCheck = await SignalRTenantIsolation.ValidateHubCallerScopeAsync(
            mpContext,
            branchValidator: null,
            requireCompany: true,
            requestedBranchId: branchId,
            cancellationToken: ct);

        Console.WriteLine($"SignalR Groups: {tGroup}, {cGroup}, {cbGroup}, {uGroup}, {tuGroup}, {tcGroup}, {tcbGroup}; ScopeValid={syncSignalRCheck.IsSuccess && asyncSignalRCheck.IsSuccess}");
    }

    public static async Task ExecuteSqlServerSessionContextWorkflowAsync(DbConnection connection, ITenantContext tenantContext, CancellationToken ct = default)
    {
        Console.WriteLine("--- Executing SQL Server SESSION_CONTEXT Workflow ---");

        await using var transaction = await SqlServerSessionContextExtensions.BeginTenantTransactionAsync(
            connection,
            tenantContext,
            IsolationLevel.ReadCommitted,
            SqlServerSessionContextExtensions.DefaultTenantSessionKey,
            readOnly: false,
            cancellationToken: ct);

        var unwrapped = SqlServerSessionContextExtensions.UnwrapTenantTransaction(transaction);
        _ = await connection.QueryAsync<Invoice>(
            new CommandDefinition("SELECT * FROM invoices WHERE tenant_id = @TenantId", tenantContext.CreateTenantParameters(), transaction: unwrapped, cancellationToken: ct));

        await transaction.CommitAsync(ct);

        await SqlServerSessionContextExtensions.ResetTenantSessionContextAsync(connection, sessionKey: SqlServerSessionContextExtensions.DefaultTenantSessionKey, cancellationToken: ct);
    }

    public static async Task ExecuteMySqlSessionVariableWorkflowAsync(DbConnection connection, ITenantContext tenantContext, CancellationToken ct = default)
    {
        Console.WriteLine("--- Executing MySQL Session Variable Workflow ---");

        await using var transaction = await MySqlTenantExtensions.BeginTenantTransactionAsync(
            connection,
            tenantContext,
            IsolationLevel.ReadCommitted,
            MySqlTenantExtensions.DefaultTenantVariableName,
            ct);

        var unwrapped = MySqlTenantExtensions.UnwrapTenantTransaction(transaction);
        _ = await connection.QueryAsync<Invoice>(
            new CommandDefinition("SELECT * FROM invoices WHERE tenant_id = @TenantId", tenantContext.CreateTenantParameters(), transaction: unwrapped, cancellationToken: ct));

        await transaction.CommitAsync(ct);

        await MySqlTenantExtensions.ResetTenantSessionVariableAsync(connection, variableName: MySqlTenantExtensions.DefaultTenantVariableName, cancellationToken: ct);
    }

    public static async Task ExecuteMariaDbSessionVariableWorkflowAsync(DbConnection connection, ITenantContext tenantContext, CancellationToken ct = default)
    {
        Console.WriteLine("--- Executing MariaDB Session Variable Workflow ---");

        await using var transaction = await MariaDbTenantExtensions.BeginTenantTransactionAsync(
            connection,
            tenantContext,
            IsolationLevel.ReadCommitted,
            MariaDbTenantExtensions.DefaultTenantVariableName,
            ct);

        var unwrapped = MariaDbTenantExtensions.UnwrapTenantTransaction(transaction);
        _ = await connection.QueryAsync<Invoice>(
            new CommandDefinition("SELECT * FROM invoices WHERE tenant_id = @TenantId", tenantContext.CreateTenantParameters(), transaction: unwrapped, cancellationToken: ct));

        await transaction.CommitAsync(ct);

        await MariaDbTenantExtensions.ResetTenantSessionVariableAsync(connection, variableName: MariaDbTenantExtensions.DefaultTenantVariableName, cancellationToken: ct);
    }

    public static async Task ExecuteOracleVpdWorkflowAsync(DbConnection connection, ITenantContext tenantContext, CancellationToken ct = default)
    {
        Console.WriteLine("--- Executing Oracle VPD Workflow ---");

        await using var transaction = await OracleVpdExtensions.BeginTenantTransactionAsync(
            connection,
            tenantContext,
            IsolationLevel.ReadCommitted,
            setClientIdProperty: true,
            cancellationToken: ct);

        var unwrapped = OracleVpdExtensions.UnwrapTenantTransaction(transaction);
        await OracleVpdExtensions.SetTenantVpdIdentifierAsync(connection, unwrapped, tenantContext.RequiredTenant.Id.ToString(), setClientIdProperty: false, cancellationToken: ct);

        _ = await connection.QueryAsync<Invoice>(
            new CommandDefinition("SELECT * FROM invoices WHERE tenant_id = @TenantId", tenantContext.CreateTenantParameters(), transaction: unwrapped, cancellationToken: ct));

        await transaction.CommitAsync(ct);

        await OracleVpdExtensions.ResetTenantVpdContextAsync(connection, cancellationToken: ct);
    }

    public static async Task ExecuteSqliteWorkflowAsync(DbConnection connection, ITenantContext tenantContext, CancellationToken ct = default)
    {
        Console.WriteLine("--- Executing SQLite Temporary Table Workflow ---");

        await using var transaction = await SqliteTenantExtensions.BeginTenantTransactionAsync(
            connection,
            tenantContext,
            IsolationLevel.ReadCommitted,
            ct);

        var unwrapped = SqliteTenantExtensions.UnwrapTenantTransaction(transaction);
        _ = await connection.QueryAsync<Invoice>(
            new CommandDefinition("SELECT * FROM invoices WHERE tenant_id = @TenantId", tenantContext.CreateTenantParameters(), transaction: unwrapped, cancellationToken: ct));

        await transaction.CommitAsync(ct);

        await SqliteTenantExtensions.ResetTenantContextAsync(connection, cancellationToken: ct);
    }

    public static async Task RunAllLevel4Async(CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 4: Advanced Database Dialects, 5-Plane RLS, SignalR & Roslyn Analyzers ===");

        var tenantCtx = TenantContext.Create(SeedTenants.CreateAcme(), TenantResolutionSource.JwtClaim);
        using var fakeConn = new FakeDbConnection();
        fakeConn.Open();

        await ExecutePostgreSqlRlsWorkflowAsync(fakeConn, tenantCtx, ct);
        await ExecuteSqlServerSessionContextWorkflowAsync(fakeConn, tenantCtx, ct);
        await ExecuteMySqlSessionVariableWorkflowAsync(fakeConn, tenantCtx, ct);
        await ExecuteMariaDbSessionVariableWorkflowAsync(fakeConn, tenantCtx, ct);
        await ExecuteOracleVpdWorkflowAsync(fakeConn, tenantCtx, ct);
        await ExecuteSqliteWorkflowAsync(fakeConn, tenantCtx, ct);
        await ExecuteMultiPlaneAndUnifiedRlsWorkflowAsync(ct);
    }

    private sealed class ShowcaseBranchContext(Guid? branchId, IReadOnlyList<Guid> allowedBranchIds, bool allBranchesAllowed) : IBranchContext
    {
        public Guid? BranchId => branchId;
        public IReadOnlyList<Guid> AllowedBranchIds => allowedBranchIds;
        public bool AllBranchesAllowed => allBranchesAllowed;
    }

    private sealed class ShowcaseOrganizationContext(ITenantInfo tenant, Guid companyId, Guid branchId, IReadOnlyList<Guid> allowedBranchIds) : IOrganizationContext
    {
        public ITenantInfo? Tenant => tenant;
        public bool IsResolved => true;
        public TenantResolutionSource Source => TenantResolutionSource.ExplicitScope;
        public Guid? CompanyId => companyId;
        public Guid? BranchId => branchId;
        public IReadOnlyList<Guid> AllowedBranchIds => allowedBranchIds;
        public bool AllBranchesAllowed => false;
    }

    private sealed class MultiResultReader(IReadOnlyList<(string[] Columns, object?[][] Rows)> resultSets) : DbDataReader
    {
        private int _resultIndex;
        private int _rowIndex = -1;
        private bool _closed;

        public override int FieldCount => resultSets[_resultIndex].Columns.Length;
        public override bool HasRows => resultSets[_resultIndex].Rows.Length > 0;
        public override bool IsClosed => _closed;
        public override int RecordsAffected => resultSets[_resultIndex].Rows.Length;
        public override int Depth => 0;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));

        public override bool Read()
        {
            if (_closed) return false;
            _rowIndex++;
            return _rowIndex < resultSets[_resultIndex].Rows.Length;
        }

        public override Task<bool> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Read());

        public override bool NextResult()
        {
            if (_resultIndex + 1 < resultSets.Count)
            {
                _resultIndex++;
                _rowIndex = -1;
                return true;
            }
            return false;
        }

        public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => Task.FromResult(NextResult());
        public override void Close() => _closed = true;
        public override bool IsDBNull(int ordinal) => resultSets[_resultIndex].Rows[_rowIndex][ordinal] is null or DBNull;
        public override object GetValue(int ordinal) => resultSets[_resultIndex].Rows[_rowIndex][ordinal] ?? DBNull.Value;
        public override int GetValues(object[] values)
        {
            var count = Math.Min(values.Length, FieldCount);
            for (int i = 0; i < count; i++) values[i] = GetValue(i);
            return count;
        }
        public override string GetName(int ordinal) => resultSets[_resultIndex].Columns[ordinal];
        public override int GetOrdinal(string name) => Array.FindIndex(resultSets[_resultIndex].Columns, c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
        public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;
        public override Type GetFieldType(int ordinal) => resultSets[_resultIndex].Rows.Length > 0 && resultSets[_resultIndex].Rows[0][ordinal] is { } v ? v.GetType() : typeof(object);
        public override bool GetBoolean(int ordinal) => (bool)GetValue(ordinal);
        public override byte GetByte(int ordinal) => (byte)GetValue(ordinal);
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => 0;
        public override char GetChar(int ordinal) => (char)GetValue(ordinal);
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => 0;
        public override DateTime GetDateTime(int ordinal) => (DateTime)GetValue(ordinal);
        public override decimal GetDecimal(int ordinal) => (decimal)GetValue(ordinal);
        public override double GetDouble(int ordinal) => (double)GetValue(ordinal);
        public override float GetFloat(int ordinal) => (float)GetValue(ordinal);
        public override Guid GetGuid(int ordinal)
        {
            var val = GetValue(ordinal);
            return val is TenantId tid ? tid.Value : (Guid)val;
        }
        public override short GetInt16(int ordinal) => (short)GetValue(ordinal);
        public override int GetInt32(int ordinal) => (int)GetValue(ordinal);
        public override long GetInt64(int ordinal) => (long)GetValue(ordinal);
        public override string GetString(int ordinal) => (string)GetValue(ordinal);
        public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);
    }
}
