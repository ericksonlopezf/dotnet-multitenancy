// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Oracle;
using EricksonLopez.MultiTenancy.Testing;
using Oracle.ManagedDataAccess.Client;
using Testcontainers.Oracle;
using Xunit;

namespace EricksonLopez.MultiTenancy.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class OracleVpdIntegrationTests : IAsyncLifetime
{
    private readonly OracleContainer _container = new OracleBuilder("gvenzl/oracle-xe:21-slim-faststart").Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        var appCsb = new OracleConnectionStringBuilder(_container.GetConnectionString());
        var sysCsb = new OracleConnectionStringBuilder(_container.GetConnectionString())
        {
            UserID = "SYS",
            DBAPrivilege = "SYSDBA"
        };

        await using (var sysConn = new OracleConnection(sysCsb.ConnectionString))
        {
            await sysConn.OpenAsync();
            await using var grantCmd = sysConn.CreateCommand();
            grantCmd.CommandText = $"GRANT EXECUTE ON SYS.DBMS_RLS TO {appCsb.UserID}";
            await grantCmd.ExecuteNonQueryAsync();
        }

        await using var conn = new OracleConnection(_container.GetConnectionString());
        await conn.OpenAsync();

        await using (var tableCmd = conn.CreateCommand())
        {
            tableCmd.CommandText = """
                CREATE TABLE INVOICES (
                    ID VARCHAR2(36) PRIMARY KEY,
                    TENANT_ID VARCHAR2(64) NOT NULL,
                    CODE VARCHAR2(64) NOT NULL
                )
                """;
            await tableCmd.ExecuteNonQueryAsync();
        }

        await using (var fnCmd = conn.CreateCommand())
        {
            fnCmd.CommandText = """
                CREATE OR REPLACE FUNCTION GET_TENANT_PREDICATE(p_schema VARCHAR2, p_obj VARCHAR2)
                RETURN VARCHAR2 AS
                BEGIN
                    RETURN 'TENANT_ID = SYS_CONTEXT(''USERENV'', ''CLIENT_IDENTIFIER'')';
                END;
                """;
            await fnCmd.ExecuteNonQueryAsync();
        }

        await using (var policyCmd = conn.CreateCommand())
        {
            policyCmd.CommandText = """
                BEGIN
                    SYS.DBMS_RLS.ADD_POLICY(
                        object_name => 'INVOICES',
                        policy_name => 'TENANT_ISOLATION_POLICY',
                        policy_function => 'GET_TENANT_PREDICATE',
                        statement_types => 'SELECT,INSERT,UPDATE,DELETE',
                        update_check => TRUE
                    );
                END;
                """;
            await policyCmd.ExecuteNonQueryAsync();
        }
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task BeginTenantTransactionAsync_LiveOracleVpd_IsolatesRowsAndClearsIdentifierOnCompletion()
    {
        var tenantA = new TenantInfo(TenantId.NewId(), "Oracle Tenant A", isActive: true);
        var tenantB = new TenantInfo(TenantId.NewId(), "Oracle Tenant B", isActive: true);
        var ctxA = new TestTenantContext(tenantA);
        var ctxB = new TestTenantContext(tenantB);

        await using (var conn = new OracleConnection(_container.GetConnectionString()))
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctxA);
            await InsertInvoiceAsync(conn, tx, tenantA.Id.Value.ToString("D"), "ORA-A-001");
            await tx.CommitAsync();
        }

        await using (var conn = new OracleConnection(_container.GetConnectionString()))
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctxB);
            await InsertInvoiceAsync(conn, tx, tenantB.Id.Value.ToString("D"), "ORA-B-001");
            await tx.CommitAsync();
        }

        await using (var conn = new OracleConnection(_container.GetConnectionString()))
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctxA);
            var codes = await ReadCodesAsync(conn, tx);
            codes.Should().Equal("ORA-A-001");
            await tx.CommitAsync();
        }

        // After commit/dispose, CLIENT_IDENTIFIER is cleared so un-scoped session sees 0 rows
        await using (var conn = new OracleConnection(_container.GetConnectionString()))
        {
            await conn.OpenAsync();
            await using var idCmd = conn.CreateCommand();
            idCmd.CommandText = "SELECT SYS_CONTEXT('USERENV', 'CLIENT_IDENTIFIER') FROM DUAL";
            var clientIdentifier = await idCmd.ExecuteScalarAsync();
            clientIdentifier.Should().Be(DBNull.Value);

            await using var countCmd = conn.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(*) FROM INVOICES";
            var count = Convert.ToInt32(await countCmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            count.Should().Be(0);
        }
    }

    private static async Task InsertInvoiceAsync(
        OracleConnection conn,
        System.Data.Common.DbTransaction tx,
        string tenantId,
        string code)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = (OracleTransaction)OracleVpdExtensions.UnwrapTenantTransaction(tx);
        cmd.BindByName = true;
        cmd.CommandText = "INSERT INTO INVOICES (ID, TENANT_ID, CODE) VALUES (:id, :tenantId, :code)";
        cmd.Parameters.Add("id", Guid.NewGuid().ToString("D"));
        cmd.Parameters.Add("tenantId", tenantId);
        cmd.Parameters.Add("code", code);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> ReadCodesAsync(
        OracleConnection conn,
        System.Data.Common.DbTransaction tx)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = (OracleTransaction)OracleVpdExtensions.UnwrapTenantTransaction(tx);
        cmd.CommandText = "SELECT CODE FROM INVOICES ORDER BY CODE";
        var codes = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            codes.Add(reader.GetString(0));
        }

        return codes;
    }
}
