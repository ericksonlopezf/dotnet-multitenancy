// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Oracle;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MtAdvOracleRedGreenTests
{
    [Fact]
    public async Task MT_ADV_038_SetTenantVpdIdentifierAsync_Enforces64ByteUtf8LimitAndTransactionRequirement()
    {
        await using var conn = new FakeDbConnection();
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        // Null connection and null transaction guards
        DbConnection nullConn = null!;
        Func<Task> actNullConn = () => nullConn.SetTenantVpdIdentifierAsync(tx, "valid");
        await actNullConn.Should().ThrowAsync<ArgumentNullException>();

        Func<Task> actNullTx = () => conn.SetTenantVpdIdentifierAsync(null!, "valid");
        await actNullTx.Should().ThrowAsync<InvalidOperationException>();

        // Empty / whitespace identifier
        Func<Task> actEmpty = () => conn.SetTenantVpdIdentifierAsync(tx, "   ");
        await actEmpty.Should().ThrowAsync<ArgumentException>();

        // Exact 64 ASCII bytes succeeds
        var exact64 = new string('A', OracleVpdExtensions.MaxClientIdentifierBytes);
        await conn.SetTenantVpdIdentifierAsync(tx, exact64, setClientIdProperty: true);
        conn.ClientId.Should().Be(exact64);

        // 65 ASCII bytes fails closed
        var over65 = new string('A', 65);
        Func<Task> actOverAscii = () => conn.SetTenantVpdIdentifierAsync(tx, over65);
        await actOverAscii.Should().ThrowAsync<ArgumentException>();

        // 33 multi-byte UTF-8 characters (66 UTF-8 bytes, even though string.Length == 33 <= 64!) fails closed
        var multiByte = new string('é', 33);
        Func<Task> actMultiByte = () => conn.SetTenantVpdIdentifierAsync(tx, multiByte);
        await actMultiByte.Should().ThrowAsync<ArgumentException>();

        // setClientIdProperty: false does not mutate ClientId
        conn.ClientId = "unchanged";
        await conn.SetTenantVpdIdentifierAsync(tx, "t:1", setClientIdProperty: false);
        conn.ClientId.Should().Be("unchanged");
    }

    [Fact]
    public async Task MT_ADV_038_ResetTenantVpdContextAsync_DoesNotClearClientIdWhenWireCommandCanceled()
    {
        await using var conn = new FakeDbConnection { ClientId = "tenant-123" };
        await conn.OpenAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        Func<Task> act = () => ((DbConnection)conn).ResetTenantVpdContextAsync(cancellationToken: cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();

        // Managed ClientId must NOT pretend to be clean when CLEAR_IDENTIFIER did not execute
        conn.ClientId.Should().Be("tenant-123");
    }

    [Fact]
    public async Task MT_ADV_038_OracleTenantSessionTransaction_ResetsOnCommitRollbackDisposeWithCancellationTokenNone_BothGenericAndNonGeneric()
    {
        using var cts = new CancellationTokenSource();
        await using var conn = new StrictPendingTxOracleConnection();
        var ctx = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("acme").BuildContext();

        // Non-generic DbConnection overload
        DbConnection dbConn = conn;
        var tx = await dbConn.BeginTenantTransactionAsync(ctx, cancellationToken: cts.Token);
        conn.ClientId.Should().Be(ctx.RequiredTenant.Id.Value.ToString());

        await cts.CancelAsync();
        await tx.DisposeAsync();

        conn.State.Should().Be(ConnectionState.Open);
        conn.ClientId.Should().BeEmpty();
        conn.Commands[^1].CommandText.Should().Be("BEGIN DBMS_SESSION.CLEAR_IDENTIFIER; END;");

        // Non-generic DbConnection SetTenantVpdContextAsync & ResetTenantVpdContextAsync
        await using (var manualTx = await dbConn.BeginTransactionAsync())
        {
            await dbConn.SetTenantVpdContextAsync(manualTx, ctx, setClientIdProperty: true);
            conn.ClientId.Should().NotBeEmpty();
        }

        await dbConn.ResetTenantVpdContextAsync();
        conn.ClientId.Should().BeEmpty();

        // Generic BeginTenantTransactionAsync<TConnection> with CommitAsync, sync Commit, and sync Rollback
        await using (var tx2 = await conn.BeginTenantTransactionAsync(ctx))
        {
            await tx2.CommitAsync();
            conn.ClientId.Should().BeEmpty();
        }

        using (var tx3 = await conn.BeginTenantTransactionAsync(ctx))
        {
            tx3.Commit();
            conn.ClientId.Should().BeEmpty();
        }

        using (var tx4 = await conn.BeginTenantTransactionAsync(ctx))
        {
            tx4.Rollback();
            conn.ClientId.Should().BeEmpty();
        }
    }

    private sealed class StrictPendingTxOracleConnection : FakeDbConnection
    {
        private bool _hasPendingTx;

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            _hasPendingTx = true;
            var tx = new StrictPendingTx(this, isolationLevel, () => _hasPendingTx = false);
            Transactions.Add(tx);
            return tx;
        }

        protected override ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
        {
            _hasPendingTx = true;
            var tx = new StrictPendingTx(this, isolationLevel, () => _hasPendingTx = false);
            Transactions.Add(tx);
            return new(tx);
        }

        protected override DbCommand CreateDbCommand()
        {
            var cmd = new StrictPendingCmd(() => _hasPendingTx) { Connection = this };
            Commands.Add(cmd);
            return cmd;
        }
    }

    private sealed class StrictPendingTx : FakeDbTransaction
    {
        private readonly Action _onComplete;

        public StrictPendingTx(DbConnection connection, IsolationLevel isolationLevel, Action onComplete)
            : base(connection, isolationLevel) => _onComplete = onComplete;

        public override void Commit()
        {
            base.Commit();
            _onComplete();
        }

        public override Task CommitAsync(CancellationToken cancellationToken = default)
        {
            _onComplete();
            return base.CommitAsync(cancellationToken);
        }

        public override void Rollback()
        {
            base.Rollback();
            _onComplete();
        }

        public override Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            _onComplete();
            return base.RollbackAsync(cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            _onComplete();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            _onComplete();
            return base.DisposeAsync();
        }
    }

    private sealed class StrictPendingCmd : FakeDbCommand
    {
        private readonly Func<bool> _hasPendingTx;

        public StrictPendingCmd(Func<bool> hasPendingTx) => _hasPendingTx = hasPendingTx;

        public override int ExecuteNonQuery()
        {
            if (_hasPendingTx() && Transaction is null)
            {
                throw new InvalidOperationException("Pending transaction requires Transaction property.");
            }

            return base.ExecuteNonQuery();
        }

        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        {
            if (_hasPendingTx() && Transaction is null)
            {
                throw new InvalidOperationException("Pending transaction requires Transaction property.");
            }

            return base.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
