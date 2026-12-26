// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.MySql;
using EricksonLopez.MultiTenancy.Testing;
using MySqlConnector;
using Testcontainers.MySql;
using Xunit;

namespace EricksonLopez.MultiTenancy.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class MySqlSessionVariableIntegrationTests : IAsyncLifetime
{
    private readonly MySqlContainer _container = new MySqlBuilder("mysql:8.0").Build();
    private string _connectionString = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _connectionString = _container.GetConnectionString() + ";Allow User Variables=true";

        await using var conn = new MySqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE invoices (
                id CHAR(36) PRIMARY KEY,
                tenant_id CHAR(36) NOT NULL,
                code VARCHAR(64) NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task BeginTenantTransactionAsync_LiveMySql_SetsAndResetsSessionVariableAcrossViews()
    {
        var tenantA = new TenantInfo(TenantId.NewId(), "MySql Tenant A", isActive: true);
        var tenantB = new TenantInfo(TenantId.NewId(), "MySql Tenant B", isActive: true);
        var ctxA = new TestTenantContext(tenantA);
        var ctxB = new TestTenantContext(tenantB);

        await using (var conn = new MySqlConnection(_connectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO invoices (id, tenant_id, code) VALUES
                (@idA, @tenantA, 'MY-A-001'),
                (@idB, @tenantB, 'MY-B-001');
                """;
            cmd.Parameters.AddWithValue("@idA", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("@tenantA", tenantA.Id.Value.ToString("D"));
            cmd.Parameters.AddWithValue("@idB", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("@tenantB", tenantB.Id.Value.ToString("D"));
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var conn = new MySqlConnection(_connectionString))
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctxA);
            await using (var readCmd = conn.CreateCommand())
            {
                readCmd.Transaction = (MySqlTransaction)MySqlTenantExtensions.UnwrapTenantTransaction(tx);
                readCmd.CommandText = "SELECT code FROM invoices WHERE tenant_id = @app_tenant_id;";
                var code = (string?)await readCmd.ExecuteScalarAsync();
                code.Should().Be("MY-A-001");
            }

            await tx.CommitAsync();
        }

        await using (var conn = new MySqlConnection(_connectionString))
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctxB);
            await using (var readCmd = conn.CreateCommand())
            {
                readCmd.Transaction = (MySqlTransaction)MySqlTenantExtensions.UnwrapTenantTransaction(tx);
                readCmd.CommandText = "SELECT code FROM invoices WHERE tenant_id = @app_tenant_id;";
                var code = (string?)await readCmd.ExecuteScalarAsync();
                code.Should().Be("MY-B-001");
            }

            await tx.CommitAsync();
        }

        // Reset verification
        await using (var conn = new MySqlConnection(_connectionString))
        {
            await conn.OpenAsync();
            await using var checkCmd = conn.CreateCommand();
            checkCmd.CommandText = "SELECT @app_tenant_id;";
            var result = await checkCmd.ExecuteScalarAsync();
            result.Should().Be(DBNull.Value);
        }
    }
}
