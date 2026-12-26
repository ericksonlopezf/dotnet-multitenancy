// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Sqlite;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.Data.Sqlite;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MtAdvSqliteRedGreenTests
{
    [Theory]
    [InlineData("acme;Data Source=victim.db;Cache=Shared")]
    [InlineData("acme=1")]
    [InlineData("acme'quote")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("CON")]
    [InlineData("nul")]
    [InlineData("AUX")]
    [InlineData("COM1")]
    [InlineData("LPT9")]
    public void MT_ADV_039_SqliteConnectionFactory_RejectsKeywordInjectionDotAndReservedDeviceNames(string maliciousName)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "elmt-audit-" + Guid.NewGuid().ToString("N"));
        try
        {
            var factory = new SqliteTenantConnectionFactory($"Data Source={tempRoot}/{{Name}}.db");
            var maliciousTenant = new TenantInfo(TenantId.NewId(), maliciousName);

            Action inject = () => _ = factory.BuildConnectionString(maliciousTenant);
            inject.Should().Throw<ArgumentException>();
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void MT_ADV_039_SqliteConnectionFactory_RejectsUnexpandedTemplateEmptyInactiveUncTraversalAndPreservesPosixLeadingSlash()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "elmt-audit-root-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1. Unexpanded {tenant} placeholder fails closed
            var typoFactory = new SqliteTenantConnectionFactory($"Data Source={tempRoot}/{{tenant}}.db");
            var validTenant = new TenantInfo(TenantId.NewId(), "acme");
            Action unexpanded = () => _ = typoFactory.BuildConnectionString(validTenant);
            unexpanded.Should().Throw<ArgumentException>();

            // 2. Placeholder outside Data Source fails closed
            var badKeywordFactory = new SqliteTenantConnectionFactory($"Data Source={tempRoot}/{{TenantId}}.db;Password={{Name}}");
            Action badKeyword = () => _ = badKeywordFactory.BuildConnectionString(validTenant);
            badKeyword.Should().Throw<ArgumentException>();

            // 3. Empty TenantId and inactive tenant fail closed
            var factory = new SqliteTenantConnectionFactory($"Data Source={tempRoot}/{{TenantId}}.db");
            var emptyTenant = new TenantInfo(TenantId.Empty, "empty");
            Action actEmpty = () => _ = factory.BuildConnectionString(emptyTenant);
            actEmpty.Should().Throw<TenantNotFoundException>();

            var inactiveTenant = new TenantInfo(TenantId.NewId(), "suspended", isActive: false);
            Action actInactive = () => _ = factory.BuildConnectionString(inactiveTenant);
            actInactive.Should().Throw<TenantInactiveException>();

            // 4. UNC path and directory traversal in explicit tenant.ConnectionString fail closed
            var uncTenant = new TenantInfo(TenantId.NewId(), "unc", @"Data Source=\\attacker.evil\share\t.db");
            Action actUnc = () => _ = factory.BuildConnectionString(uncTenant);
            actUnc.Should().Throw<ArgumentException>();

            var uriAuthorityTenant = new TenantInfo(TenantId.NewId(), "uri-unc", "Data Source=file://attacker.evil/share/t.db");
            Action actUriUnc = () => _ = factory.BuildConnectionString(uriAuthorityTenant);
            actUriUnc.Should().Throw<ArgumentException>();

            var traversalTenant = new TenantInfo(TenantId.NewId(), "trav", $"Data Source={tempRoot}/../escaped.db");
            Action actTraversal = () => _ = factory.BuildConnectionString(traversalTenant);
            actTraversal.Should().Throw<ArgumentException>();

            var dotTenant = new TenantInfo(TenantId.NewId(), "dot", "Data Source=.");
            Action actDot = () => _ = factory.BuildConnectionString(dotTenant);
            actDot.Should().Throw<ArgumentException>();

            // 5. POSIX file:/var/lib/app/t1.db preserves leading '/'
            var posixNormalized = SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath("file:/var/lib/app/t1.db?cache=shared", "dataSource");
            posixNormalized.Should().Be("/var/lib/app/t1.db");

            var posixLocalhost = SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath("file://localhost/var/lib/app/t1.db", "dataSource");
            posixLocalhost.Should().Be("/var/lib/app/t1.db");

            var winDriveUri = SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath("file:///C:/data/t1.db", "dataSource");
            winDriveUri.Should().Be("C:/data/t1.db");

            Action emptyPath = () => _ = SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath("file:", "dataSource");
            emptyPath.Should().Throw<ArgumentException>();
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MT_ADV_039_SqliteBeginTenantTransaction_CleansTempTableBeforeReturningToPool_AndResetWorksOnFreshConnection()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"elmt-pool-{Guid.NewGuid():N}.db");
        var connStr = new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = true }.ToString();
        try
        {
            var ctxA = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("tenant-a").BuildContext();

            // Fresh connection ResetTenantContextAsync & ResetTenantContext must NOT throw "no such table"
            await using (var freshConn = new SqliteConnection(connStr))
            {
                await freshConn.OpenAsync();
                await freshConn.ResetTenantContextAsync();
                freshConn.ResetTenantContext();
            }

            using var cts = new CancellationTokenSource();
            await using (var conn1 = new SqliteConnection(connStr))
            {
                await conn1.OpenAsync();
                var tx = await conn1.BeginTenantTransactionAsync(ctxA, cancellationToken: cts.Token);
                ((SqliteTenantSessionTransaction)tx).InnerTransaction.Should().NotBeNull();
                await tx.CommitAsync();
                await cts.CancelAsync();
                await tx.DisposeAsync();
            }

            // Reopen from the SAME pool without establishing a tenant transaction: temp._current_tenant MUST NOT survive!
            await using (var conn2 = new SqliteConnection(connStr))
            {
                await conn2.OpenAsync();
                await using var checkCmd = conn2.CreateCommand();
                checkCmd.CommandText = "SELECT COUNT(*) FROM sqlite_temp_master WHERE type='table' AND name='_current_tenant';";
                var survivingTables = Convert.ToInt64(await checkCmd.ExecuteScalarAsync());
                survivingTables.Should().Be(0L, "pooled SQLite connections must not retain previous tenant's temp._current_tenant table");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public async Task E2E_05_RealSqliteEndToEnd_PerTenantDatabaseIsolationAndTempTableRollbackIsolation()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"elmt-e2e05-{Guid.NewGuid():N}");
        try
        {
            var factory = new SqliteTenantConnectionFactory($"Data Source={tempRoot}/{{Name}}_{{TenantId}}.db;Pooling=True");
            var tenantA = new TenantInfo(TenantId.NewId(), "alpha");
            var tenantB = new TenantInfo(TenantId.NewId(), "bravo");
            var ctxA = new TenantContextBuilder().WithId(tenantA.Id).WithName(tenantA.Name).BuildContext();
            var ctxB = new TenantContextBuilder().WithId(tenantB.Id).WithName(tenantB.Name).BuildContext();

            // 1. Database-per-tenant physical file isolation
            await using (var connA = factory.CreateConnection(tenantA))
            {
                await connA.OpenAsync();
                await using var cmd = connA.CreateCommand();
                cmd.CommandText = "CREATE TABLE invoices (id INTEGER PRIMARY KEY, amount INTEGER); INSERT INTO invoices VALUES (1, 500);";
                await cmd.ExecuteNonQueryAsync();
            }

            await using (var connB = factory.CreateConnection(tenantB))
            {
                await connB.OpenAsync();
                await using var cmd = connB.CreateCommand();
                cmd.CommandText = "CREATE TABLE invoices (id INTEGER PRIMARY KEY, amount INTEGER);";
                await cmd.ExecuteNonQueryAsync();

                cmd.CommandText = "SELECT COUNT(*) FROM invoices;";
                Convert.ToInt64(await cmd.ExecuteScalarAsync()).Should().Be(0L);
            }

            // 2. Shared SQLite DB using temp._current_tenant view filtering + Rollback / Dispose cleanup
            var sharedPath = Path.Combine(tempRoot, "shared.db");
            var sharedConnStr = new SqliteConnectionStringBuilder { DataSource = sharedPath, Pooling = true }.ToString();

            await using (var setupConn = new SqliteConnection(sharedConnStr))
            {
                await setupConn.OpenAsync();
                await using var cmd = setupConn.CreateCommand();
                cmd.CommandText =
                    "CREATE TABLE ledger (id INTEGER PRIMARY KEY, tenant_id TEXT NOT NULL, note TEXT NOT NULL);" +
                    $"INSERT INTO ledger (id, tenant_id, note) VALUES (1, '{tenantA.Id.Value}', 'A-secret'), (2, '{tenantB.Id.Value}', 'B-secret');";
                await cmd.ExecuteNonQueryAsync();
            }

            await using (var sharedConn = new SqliteConnection(sharedConnStr))
            {
                await sharedConn.OpenAsync();
                await using (var txA = (SqliteTenantSessionTransaction)await sharedConn.BeginTenantTransactionAsync(ctxA))
                {
                    await using var q = sharedConn.CreateCommand();
                    q.Transaction = (SqliteTransaction)txA.InnerTransaction;
                    q.CommandText = "SELECT note FROM ledger WHERE tenant_id = (SELECT tenant_id FROM temp._current_tenant);";
                    var note = (string?)await q.ExecuteScalarAsync();
                    note.Should().Be("A-secret");
                    await txA.RollbackAsync();
                }

                // After RollbackAsync, temp._current_tenant is already dropped on the still-open connection
                await using (var txB = (SqliteTenantSessionTransaction)await sharedConn.BeginTenantTransactionAsync(ctxB))
                {
                    await using var q = sharedConn.CreateCommand();
                    q.Transaction = (SqliteTransaction)txB.InnerTransaction;
                    q.CommandText = "SELECT note FROM ledger WHERE tenant_id = (SELECT tenant_id FROM temp._current_tenant);";
                    var note = (string?)await q.ExecuteScalarAsync();
                    note.Should().Be("B-secret");
                }
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SqliteTenantSessionTransaction_UnitPermutations_CoversSyncAsyncFailureAndNullGuards()
    {
        var innerTx = Substitute.For<DbTransaction>();
        var conn = new FakeDbConnection();
        conn.Open();

        Action nullTx = () => _ = new SqliteTenantSessionTransaction(null!, conn, _ => Task.CompletedTask);
        nullTx.Should().Throw<ArgumentNullException>();

        Action nullConn = () => _ = new SqliteTenantSessionTransaction(innerTx, null!, _ => Task.CompletedTask);
        nullConn.Should().Throw<ArgumentNullException>();

        Action nullReset = () => _ = new SqliteTenantSessionTransaction(innerTx, conn, null!);
        nullReset.Should().Throw<ArgumentNullException>();

        DbConnection nullResetConn = null!;
        Action nullSyncExt = () => nullResetConn.ResetTenantContext();
        nullSyncExt.Should().Throw<ArgumentNullException>();

        // Sync Commit & Rollback + sync Dispose without syncResetAction
        var asyncResetRan = false;
        using (var tx1 = new SqliteTenantSessionTransaction(innerTx, conn, _ => { asyncResetRan = true; return Task.CompletedTask; }))
        {
            _ = tx1.Connection;
            tx1.Commit();
        }
        asyncResetRan.Should().BeTrue();

        using (var tx2 = new SqliteTenantSessionTransaction(innerTx, conn, _ => Task.CompletedTask, _ => { }))
        {
            tx2.Rollback();
        }

        // Failing reset severs connection
        var connFail = new FakeDbConnection();
        connFail.Open();
        await using (var txFail = new SqliteTenantSessionTransaction(innerTx, connFail, _ => Task.FromException(new InvalidOperationException("boom"))))
        {
        }
        connFail.State.Should().Be(ConnectionState.Closed);

        var connFailSync = new FakeDbConnection();
        connFailSync.Open();
        using (var txFailSync = new SqliteTenantSessionTransaction(innerTx, connFailSync, _ => Task.CompletedTask, _ => throw new InvalidOperationException("boom")))
        {
        }
        connFailSync.State.Should().Be(ConnectionState.Closed);

        // Additional URI, localhost drive letter, remote authority, dot-current-dir, and in-memory branches
        var localDriveFactory = new SqliteTenantConnectionFactory("Data Source=file://localhost/C:/temp/elmt_tenants/{Name}.db?mode=rwc");
        var validTenant = new TenantInfo(TenantId.NewId(), "acme", isActive: true);
        localDriveFactory.BuildConnectionString(validTenant).Should().Contain("acme.db");

        Action actRemoteUri = () => new SqliteTenantConnectionFactory("Data Source=file://attacker.host/share/{Name}.db").BuildConnectionString(validTenant);
        actRemoteUri.Should().Throw<ArgumentException>().WithMessage("*Remote network authorities*");

        Action actEmptyUriAuthority = () => new SqliteTenantConnectionFactory("Data Source=file://").BuildConnectionString(validTenant);
        actEmptyUriAuthority.Should().Throw<ArgumentException>();

        Action actDotDir = () => new SqliteTenantConnectionFactory("Data Source=.").BuildConnectionString(validTenant);
        actDotDir.Should().Throw<ArgumentException>().WithMessage("*current directory*");

        var memModeFactory = new SqliteTenantConnectionFactory("Data Source=file:{Name}?mode=memory");
        memModeFactory.BuildConnectionString(validTenant).Should().Contain("mode=memory");

        var explicitMemTenant = new TenantInfo(TenantId.NewId(), "mem-tenant", isActive: true, connectionString: "Data Source=:memory:");
        localDriveFactory.BuildConnectionString(explicitMemTenant).Should().Be("Data Source=:memory:");

        var explicitFileOnMemTemplate = new TenantInfo(TenantId.NewId(), "file-on-mem", isActive: true, connectionString: "Data Source=local_override.db");
        memModeFactory.BuildConnectionString(explicitFileOnMemTemplate).Should().Be("Data Source=local_override.db");

        var explicitEmptySourceTenant = new TenantInfo(TenantId.NewId(), "empty-ds", isActive: true, connectionString: "Mode=ReadWriteCreate");
        Action actEmptyExplicitSource = () => localDriveFactory.BuildConnectionString(explicitEmptySourceTenant);
        actEmptyExplicitSource.Should().Throw<ArgumentException>().WithMessage("*must not be empty*");
    }
}
