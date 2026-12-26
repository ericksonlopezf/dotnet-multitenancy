// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.MariaDb;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MtAdvMariaDbRedGreenTests
{
    [Theory]
    [InlineData("app_tenant_id = '1'; DROP TABLE users; --")]
    [InlineData("1leading_digit")]
    [InlineData("@@@")]
    [InlineData("invalid-name")]
    [InlineData("a.b")]
    public async Task MT_ADV_037_MariaDbSessionVariable_RejectsSqlInjectionAndMalformedVariableNames(string badVar)
    {
        await using var conn = new FakeDbConnection();
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var ctx = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("acme").BuildContext();

        Func<Task> actSet = () => conn.SetTenantSessionVariableAsync(tx, ctx, badVar);
        await actSet.Should().ThrowAsync<ArgumentException>();

        Func<Task> actResetAsync = () => conn.ResetTenantSessionVariableAsync(tx, badVar);
        await actResetAsync.Should().ThrowAsync<ArgumentException>();

        Action actResetSync = () => conn.ResetTenantSessionVariable(tx, badVar);
        actResetSync.Should().Throw<ArgumentException>();

        Func<Task> actBegin = () => conn.BeginTenantTransactionAsync(ctx, variableName: badVar);
        await actBegin.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task MT_ADV_037_MariaDbVariableName_Exceeding64Characters_ThrowsArgumentException()
    {
        await using var conn = new FakeDbConnection();
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var ctx = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("acme").BuildContext();

        var maxAllowed = new string('a', 64);
        await conn.SetTenantSessionVariableAsync(tx, ctx, maxAllowed);

        var overLimit = new string('a', 65);
        Func<Task> act = () => conn.SetTenantSessionVariableAsync(tx, ctx, overLimit);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task MT_ADV_037_MariaDbTenantSessionTransaction_ResetsSessionEvenWhenCallerTokenIsAlreadyCanceled()
    {
        using var cts = new CancellationTokenSource();
        await using var conn = new FakeDbConnection();
        await conn.OpenAsync();
        var ctx = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("acme").BuildContext();

        var tx = await conn.BeginTenantTransactionAsync(ctx, cancellationToken: cts.Token);
        await cts.CancelAsync();

        await tx.DisposeAsync();

        conn.Commands.Should().Contain(
            c => c.CommandText.Contains("NULL", StringComparison.OrdinalIgnoreCase),
            "session cleanup on DisposeAsync must execute with CancellationToken.None even after request timeout/cancellation");
    }

    [Fact]
    public async Task MT_ADV_037_MariaDbTenantSessionTransaction_DisposesInnerBeforeResetAndResetsImmediatelyOnCommitAndRollback()
    {
        await using var conn = new StrictPendingTxConnection();
        await conn.OpenAsync();
        var ctx1 = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("t1").BuildContext();
        var ctx2 = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("t2").BuildContext();

        // 1. Uncommitted exception unwind: inner tx must be disposed BEFORE transaction-less reset runs
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctx1);
        }

        conn.State.Should().Be(ConnectionState.Open);
        conn.HasPendingTransaction.Should().BeFalse();

        // 2. CommitAsync resets immediately before DisposeAsync, allowing consecutive transaction reuse
        {
            await using var tx = await conn.BeginTenantTransactionAsync(ctx2);
            await tx.CommitAsync();
            conn.Commands[^1].CommandText.Should().Be("SET @app_tenant_id = NULL;");
        }

        var countAfterCommit = conn.Commands.Count;
        countAfterCommit.Should().Be(4);

        // 3. Synchronous Commit and Rollback paths also reset once
        {
            using var tx = await conn.BeginTenantTransactionAsync(ctx1);
            tx.Commit();
        }

        {
            using var tx = await conn.BeginTenantTransactionAsync(ctx2);
            tx.Rollback();
        }

        conn.State.Should().Be(ConnectionState.Open);
    }

    private sealed class StrictPendingTxConnection : FakeDbConnection
    {
        public bool HasPendingTransaction { get; private set; }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            HasPendingTransaction = true;
            var tx = new StrictPendingTx(this, isolationLevel, () => HasPendingTransaction = false);
            Transactions.Add(tx);
            return tx;
        }

        protected override ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
        {
            HasPendingTransaction = true;
            var tx = new StrictPendingTx(this, isolationLevel, () => HasPendingTransaction = false);
            Transactions.Add(tx);
            return new(tx);
        }

        protected override DbCommand CreateDbCommand()
        {
            var cmd = new StrictPendingCmd(() => HasPendingTransaction) { Connection = this };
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
                throw new InvalidOperationException("ExecuteNonQuery requires the command to have a transaction when the connection assigned to the command is in a pending local transaction.");
            }

            return base.ExecuteNonQuery();
        }

        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        {
            if (_hasPendingTx() && Transaction is null)
            {
                throw new InvalidOperationException("ExecuteNonQueryAsync requires the command to have a transaction when the connection assigned to the command is in a pending local transaction.");
            }

            return base.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
