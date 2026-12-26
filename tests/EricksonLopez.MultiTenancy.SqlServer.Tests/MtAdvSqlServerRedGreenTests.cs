// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.SqlServer;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MtAdvSqlServerRedGreenTests
{
    [Fact]
    public async Task MT_ADV_036_BeginTenantTransactionAsync_RejectsReadOnlyTrueAndInvalidSessionKey()
    {
        await using var conn = new FakeDbConnection();
        var ctx = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("acme").BuildContext();

        Func<Task> actReadOnly = () => conn.BeginTenantTransactionAsync(ctx, readOnly: true);
        await actReadOnly.Should().ThrowAsync<ArgumentException>().WithParameterName("readOnly");

        Func<Task> actEmptyKey = () => conn.BeginTenantTransactionAsync(ctx, sessionKey: "   ");
        await actEmptyKey.Should().ThrowAsync<ArgumentException>().WithParameterName("sessionKey");
    }

    [Fact]
    public async Task MT_ADV_036_TenantSessionTransaction_ResetsWithCancellationTokenNoneAndDisposesInnerBeforeReset()
    {
        using var cts = new CancellationTokenSource();
        await using var conn = new StrictPendingTxSqlConnection();
        await conn.OpenAsync();
        var ctx = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("acme").BuildContext();

        // 1. Uncommitted exception unwind with already-canceled caller token
        var tx = await conn.BeginTenantTransactionAsync(ctx, cancellationToken: cts.Token);
        await cts.CancelAsync();
        await tx.DisposeAsync();

        conn.State.Should().Be(ConnectionState.Open);
        conn.Commands[^1].CommandText.Should().Be("EXEC sp_set_session_context @key = @Key, @value = NULL, @read_only = 0;");

        // 2. CommitAsync immediately resets session context before DisposeAsync
        await using (var tx2 = await conn.BeginTenantTransactionAsync(ctx))
        {
            await tx2.CommitAsync();
            conn.Commands[^1].CommandText.Should().Be("EXEC sp_set_session_context @key = @Key, @value = NULL, @read_only = 0;");
        }

        // 3. Sync Commit / Rollback also reset cleanly without duplicate resets on Dispose
        using (var tx3 = await conn.BeginTenantTransactionAsync(ctx))
        {
            tx3.Commit();
        }

        using (var tx4 = await conn.BeginTenantTransactionAsync(ctx))
        {
            tx4.Rollback();
        }

        conn.State.Should().Be(ConnectionState.Open);
    }

    [Fact]
    public async Task MT_ADV_036_ResetTenantSessionContextAsync_CancelledToken_ThrowsOperationCanceledException()
    {
        await using var conn = new FakeDbConnection();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        Func<Task> act = () => conn.ResetTenantSessionContextAsync(cancellationToken: cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private sealed class StrictPendingTxSqlConnection : FakeDbConnection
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
