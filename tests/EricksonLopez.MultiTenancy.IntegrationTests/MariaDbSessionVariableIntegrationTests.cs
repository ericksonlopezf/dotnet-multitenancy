// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using EricksonLopez.MultiTenancy.MariaDb;
using EricksonLopez.MultiTenancy.Testing;
using MySqlConnector;
using Xunit;

namespace EricksonLopez.MultiTenancy.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class MariaDbSessionVariableIntegrationTests : IAsyncLifetime
{
    private readonly IContainer _container = new ContainerBuilder("mariadb:11")
        .WithEnvironment("MARIADB_ROOT_PASSWORD", "mariadb_secret")
        .WithEnvironment("MARIADB_DATABASE", "multitenancy")
        .WithPortBinding(3306, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(3306))
        .Build();

    private string _connectionString = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var port = _container.GetMappedPublicPort(3306);
        _connectionString = $"Server={_container.Hostname};Port={port};Database=multitenancy;Uid=root;Pwd=mariadb_secret;Allow User Variables=true;";

        Exception? lastException = null;
        for (var attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS invoices (
                        id CHAR(36) PRIMARY KEY,
                        tenant_id CHAR(36) NOT NULL,
                        code VARCHAR(64) NOT NULL
                    );
                    """;
                await cmd.ExecuteNonQueryAsync();
                return;
            }
            catch (Exception ex) when (attempt < 29)
            {
                lastException = ex;
                await Task.Delay(1000);
            }
        }

        throw new InvalidOperationException("MariaDB container failed to become ready.", lastException);
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task BeginTenantTransactionAsync_LiveMariaDb_SetsAndResetsSessionVariableAcrossViews()
    {
        var tenantA = new TenantInfo(TenantId.NewId(), "MariaDB Tenant A", isActive: true);
        var tenantB = new TenantInfo(TenantId.NewId(), "MariaDB Tenant B", isActive: true);
        var ctxA = new TestTenantContext(tenantA);
        var ctxB = new TestTenantContext(tenantB);

        await using (var conn = new MySqlConnection(_connectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO invoices (id, tenant_id, code) VALUES
                (@idA, @tenantA, 'MDB-A-001'),
                (@idB, @tenantB, 'MDB-B-001');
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
                readCmd.Transaction = (MySqlTransaction)MariaDbTenantExtensions.UnwrapTenantTransaction(tx);
                readCmd.CommandText = "SELECT code FROM invoices WHERE tenant_id = @app_tenant_id;";
                var code = (string?)await readCmd.ExecuteScalarAsync();
                code.Should().Be("MDB-A-001");
            }

            await tx.CommitAsync();
        }

        await using (var conn = new MySqlConnection(_connectionString))
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctxB);
            await using (var readCmd = conn.CreateCommand())
            {
                readCmd.Transaction = (MySqlTransaction)MariaDbTenantExtensions.UnwrapTenantTransaction(tx);
                readCmd.CommandText = "SELECT code FROM invoices WHERE tenant_id = @app_tenant_id;";
                var code = (string?)await readCmd.ExecuteScalarAsync();
                code.Should().Be("MDB-B-001");
            }

            await tx.CommitAsync();
        }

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
