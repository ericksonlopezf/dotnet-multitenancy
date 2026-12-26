// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.MySql;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MtAdvMySqlRedGreenTests
{
    [Theory]
    [InlineData("1leading_digit")]
    [InlineData("@@@")]
    [InlineData("app_tenant_id = '1'; DROP TABLE users; --")]
    public async Task MT_ADV_037_MySqlVariableName_RejectsLeadingDigitAndInjectionAndOver64Chars(string badVar)
    {
        await using var conn = new FakeDbConnection();
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var ctx = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("acme").BuildContext();

        Func<Task> actSet = () => conn.SetTenantSessionVariableAsync(tx, ctx, badVar);
        await actSet.Should().ThrowAsync<ArgumentException>();

        Func<Task> actBegin = () => conn.BeginTenantTransactionAsync(ctx, variableName: badVar);
        await actBegin.Should().ThrowAsync<ArgumentException>();

        var overLimit = new string('x', 65);
        Func<Task> actOver = () => conn.SetTenantSessionVariableAsync(tx, ctx, overLimit);
        await actOver.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task MT_ADV_037_MySqlTenantSessionTransaction_ResetsWithCancellationTokenNoneAndDisposesInnerFirst()
    {
        using var cts = new CancellationTokenSource();
        await using var conn = new StrictPendingTxMySqlConnection();
        await conn.OpenAsync();
        var ctx = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("acme").BuildContext();

        var tx = await conn.BeginTenantTransactionAsync(ctx, cancellationToken: cts.Token);
        await cts.CancelAsync();
        await tx.DisposeAsync();

        conn.State.Should().Be(ConnectionState.Open);
        conn.Commands[^1].CommandText.Should().Be("SET @app_tenant_id = NULL;");

        await using (var tx2 = await conn.BeginTenantTransactionAsync(ctx))
        {
            await tx2.CommitAsync();
            conn.Commands[^1].CommandText.Should().Be("SET @app_tenant_id = NULL;");
        }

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

    private sealed class StrictPendingTxMySqlConnection : FakeDbConnection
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
