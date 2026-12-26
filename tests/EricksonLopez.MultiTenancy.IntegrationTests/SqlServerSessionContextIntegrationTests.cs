// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.SqlServer;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;
using Xunit;

namespace EricksonLopez.MultiTenancy.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class SqlServerSessionContextIntegrationTests : IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var conn = new SqlConnection(_container.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE dbo.Invoices (
                Id UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
                TenantId UNIQUEIDENTIFIER NOT NULL,
                Code NVARCHAR(64) NOT NULL
            );
            GO
            CREATE FUNCTION dbo.fn_tenant_security_predicate(@TenantId UNIQUEIDENTIFIER)
            RETURNS TABLE
            WITH SCHEMABINDING
            AS
            RETURN SELECT 1 AS fn_securitypredicate_result
            WHERE @TenantId = TRY_CAST(SESSION_CONTEXT(N'TenantId') AS UNIQUEIDENTIFIER);
            GO
            CREATE SECURITY POLICY dbo.TenantSecurityPolicy
            ADD FILTER PREDICATE dbo.fn_tenant_security_predicate(TenantId) ON dbo.Invoices,
            ADD BLOCK PREDICATE dbo.fn_tenant_security_predicate(TenantId) ON dbo.Invoices AFTER INSERT;
            """;

        foreach (var batch in cmd.CommandText.Split("\nGO", StringSplitOptions.RemoveEmptyEntries))
        {
            await using var batchCmd = conn.CreateCommand();
            batchCmd.CommandText = batch.Trim();
            await batchCmd.ExecuteNonQueryAsync();
        }
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task BeginTenantTransactionAsync_SecurityPolicyEnabled_IsolatesTenantsAndResetsOnCompletion()
    {
        var tenantA = new TenantInfo(TenantId.NewId(), "Tenant A", isActive: true);
        var tenantB = new TenantInfo(TenantId.NewId(), "Tenant B", isActive: true);
        var ctxA = new TestTenantContext(tenantA);
        var ctxB = new TestTenantContext(tenantB);

        await using (var conn = new SqlConnection(_container.GetConnectionString()))
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctxA);
            await InsertInvoiceAsync(conn, tx, tenantA.Id.Value, "SQL-A-001");
            await tx.CommitAsync();
        }

        await using (var conn = new SqlConnection(_container.GetConnectionString()))
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctxB);
            await InsertInvoiceAsync(conn, tx, tenantB.Id.Value, "SQL-B-001");
            await tx.CommitAsync();
        }

        // Tenant A sees only SQL-A-001
        await using (var conn = new SqlConnection(_container.GetConnectionString()))
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctxA);
            var codes = await ReadInvoiceCodesAsync(conn, tx);
            codes.Should().Equal("SQL-A-001");
            await tx.CommitAsync();
        }

        // After transaction disposal, SESSION_CONTEXT is reset so un-scoped connection sees 0 rows
        await using (var conn = new SqlConnection(_container.GetConnectionString()))
        {
            await conn.OpenAsync();
            await using var checkCmd = conn.CreateCommand();
            checkCmd.CommandText = "SELECT SESSION_CONTEXT(N'TenantId');";
            var sessionVal = await checkCmd.ExecuteScalarAsync();
            sessionVal.Should().Be(DBNull.Value);

            await using var readCmd = conn.CreateCommand();
            readCmd.CommandText = "SELECT COUNT(*) FROM dbo.Invoices;";
            var count = Convert.ToInt32(await readCmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            count.Should().Be(0);
        }
    }

    private static async Task InsertInvoiceAsync(SqlConnection conn, System.Data.Common.DbTransaction tx, Guid tenantId, string code)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = (SqlTransaction)conn.BeginTransactionOrUnwrapPlaceholder(tx);
        cmd.CommandText = "INSERT INTO dbo.Invoices (Id, TenantId, Code) VALUES (@Id, @TenantId, @Code);";
        cmd.Parameters.AddWithValue("@Id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("@TenantId", tenantId);
        cmd.Parameters.AddWithValue("@Code", code);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> ReadInvoiceCodesAsync(SqlConnection conn, System.Data.Common.DbTransaction tx)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = (SqlTransaction)conn.BeginTransactionOrUnwrapPlaceholder(tx);
        cmd.CommandText = "SELECT Code FROM dbo.Invoices ORDER BY Code;";
        var codes = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            codes.Add(reader.GetString(0));
        }

        return codes;
    }
}

internal static class SqlServerTestTransactionHelper
{
    internal static System.Data.Common.DbTransaction BeginTransactionOrUnwrapPlaceholder(
        this SqlConnection _,
        System.Data.Common.DbTransaction tx) =>
        SqlServerSessionContextExtensions.UnwrapTenantTransaction(tx);
}
