// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Sqlite;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EricksonLopez.MultiTenancy.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class SqliteTenantIsolationIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public SqliteTenantIsolationIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "elmt-sqlite-int-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SqliteTenantConnectionFactory_RealDatabasePerTenantFiles_IsolatesTenantData()
    {
        var template = $"Data Source={Path.Combine(_tempDir, "{TenantId}.db")};Pooling=False;";
        var factory = new SqliteTenantConnectionFactory(template);

        var tenantA = new TenantInfo(TenantId.NewId(), "sqlite-alpha", isActive: true);
        var tenantB = new TenantInfo(TenantId.NewId(), "sqlite-beta", isActive: true);

        await using (var connA = factory.CreateConnection(tenantA))
        {
            await connA.OpenAsync();
            await using var cmd = connA.CreateCommand();
            cmd.CommandText = "CREATE TABLE notes (value TEXT NOT NULL); INSERT INTO notes (value) VALUES ('alpha-only');";
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var connB = factory.CreateConnection(tenantB))
        {
            await connB.OpenAsync();
            await using var cmd = connB.CreateCommand();
            cmd.CommandText = "CREATE TABLE notes (value TEXT NOT NULL); INSERT INTO notes (value) VALUES ('beta-only');";
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var connA = factory.CreateConnection(tenantA))
        {
            await connA.OpenAsync();
            await using var cmd = connA.CreateCommand();
            cmd.CommandText = "SELECT value FROM notes;";
            var value = (string?)await cmd.ExecuteScalarAsync();
            value.Should().Be("alpha-only");
        }
    }

    [Fact]
    public async Task BeginTenantTransactionAsync_SharedSqliteConnection_SetsAndDropsTempTableContext()
    {
        var tenantA = new TenantInfo(TenantId.NewId(), "sqlite-shared-a", isActive: true);
        var ctxA = new TestTenantContext(tenantA);

        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();

        await using (var tx = await conn.BeginTenantTransactionAsync(ctxA))
        {
            await using var readCmd = conn.CreateCommand();
            readCmd.Transaction = (SqliteTransaction)SqliteTenantExtensions.UnwrapTenantTransaction(tx);
            readCmd.CommandText = "SELECT tenant_id FROM temp._current_tenant;";
            var currentTenant = (string?)await readCmd.ExecuteScalarAsync();
            currentTenant.Should().Be(tenantA.Id.Value.ToString());
            await tx.CommitAsync();
        }

        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(*) FROM sqlite_temp_master WHERE type='table' AND name='_current_tenant';";
        var tableExists = Convert.ToInt32(await checkCmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        tableExists.Should().Be(0);
    }
}
