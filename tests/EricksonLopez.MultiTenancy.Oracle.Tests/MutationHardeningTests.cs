// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Testing;
using NSubstitute;
using Oracle.ManagedDataAccess.Client;
using Xunit;

namespace EricksonLopez.MultiTenancy.Oracle.Tests;

public sealed class MutationHardeningTests
{
    private sealed class RejectingSynchronizationContext : SynchronizationContext
    {
        private int _postCount;
        public int PostCount => Volatile.Read(ref _postCount);
        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _postCount);
            ThreadPool.QueueUserWorkItem(_ => d(state));
        }
    }

    private sealed class YieldingDbParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public override bool IsNullable { get; set; }
        [AllowNull] public override string ParameterName { get; set; } = string.Empty;
        [AllowNull] public override string SourceColumn { get; set; } = string.Empty;
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class YieldingParameterCollection : DbParameterCollection
    {
        private readonly List<DbParameter> _items = [];
        public override int Count => _items.Count;
        public override object SyncRoot => ((ICollection)_items).SyncRoot;
        public override int Add(object value) { _items.Add((DbParameter)value); return _items.Count - 1; }
        public override void AddRange(Array values) { foreach (DbParameter p in values) { _items.Add(p); } }
        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => _items.GetEnumerator();
        public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => _items.FindIndex(p => p.ParameterName == parameterName);
        public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => _items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => _items.RemoveAt(IndexOf(parameterName));
        protected override DbParameter GetParameter(int index) => _items[index];
        protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => _items[IndexOf(parameterName)] = value;
    }

    private sealed class YieldingDbCommand(YieldingOracleDbConnection conn) : DbCommand
    {
        private readonly YieldingParameterCollection _parameters = new();
        [AllowNull] public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = conn;
        protected override DbParameterCollection DbParameterCollection => _parameters;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override int ExecuteNonQuery() { conn.ExecutedSql.Add(CommandText); return 1; }

        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        {
            conn.ExecutedSql.Add(CommandText);
            if (!conn.YieldCommand)
            {
                return Task.FromResult(1);
            }

            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            ThreadPool.QueueUserWorkItem(_ => tcs.SetResult(1));
            return tcs.Task;
        }

        public override object? ExecuteScalar() => null;
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new YieldingDbParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
    }

    private sealed class YieldingDbTransaction(YieldingOracleDbConnection conn, IsolationLevel level) : DbTransaction
    {
        public int DisposeCount { get; private set; }
        public override IsolationLevel IsolationLevel => level;
        protected override DbConnection DbConnection => conn;
        public override void Commit() { }
        public override Task CommitAsync(CancellationToken cancellationToken = default)
        {
            if (!conn.YieldInnerTransaction) { return Task.CompletedTask; }
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ThreadPool.QueueUserWorkItem(_ => tcs.SetResult());
            return tcs.Task;
        }
        public override void Rollback() { }
        public override Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            if (!conn.YieldInnerTransaction) { return Task.CompletedTask; }
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ThreadPool.QueueUserWorkItem(_ => tcs.SetResult());
            return tcs.Task;
        }
        protected override void Dispose(bool disposing) { if (disposing) { DisposeCount++; } base.Dispose(disposing); }
        public override ValueTask DisposeAsync() => base.DisposeAsync();
    }

    private sealed class YieldingOracleDbConnection : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        public bool YieldInnerTransaction { get; set; } = true;
        public bool YieldCommand { get; set; } = true;
        public string? ClientId { get; set; }
        public List<string> ExecutedSql { get; } = [];
        public int CreateCommandCount { get; private set; }
        public int CloseCount { get; private set; }
        public int DisposeCount { get; private set; }
        [AllowNull] public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "XE";
        public override string DataSource => "localhost";
        public override string ServerVersion => "23.0";
        public override ConnectionState State => _state;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() { CloseCount++; _state = ConnectionState.Closed; }
        public override void Open() => _state = ConnectionState.Open;
        public override Task OpenAsync(CancellationToken cancellationToken) { _state = ConnectionState.Open; return Task.CompletedTask; }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new YieldingDbTransaction(this, isolationLevel);
        protected override ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken) =>
            ValueTask.FromResult<DbTransaction>(new YieldingDbTransaction(this, isolationLevel));
        protected override DbCommand CreateDbCommand() { CreateCommandCount++; return new YieldingDbCommand(this); }
        protected override void Dispose(bool disposing) { if (disposing) { DisposeCount++; _state = ConnectionState.Closed; } base.Dispose(disposing); }
    }

    private static async Task AssertConfigureAwaitFalseAsync(Func<Task> action)
    {
        var syncCtx = new RejectingSynchronizationContext();
        var prev = SynchronizationContext.Current;
        Task pending;
        SynchronizationContext.SetSynchronizationContext(syncCtx);
        try { pending = action(); }
        finally { SynchronizationContext.SetSynchronizationContext(prev); }
        await pending.ConfigureAwait(false);
        syncCtx.PostCount.Should().Be(0);
    }

    [Fact]
    public async Task OracleVpd_NonGenericAndGenericOverloads_ConfigureAwaitFalse_ClientId_Boundaries_And_PoolEviction_KillAllMutants()
    {
        var tid = TenantId.NewId();
        var ctx = new TenantContextBuilder().WithId(tid).WithName("acme").BuildContext();

        foreach (var (yieldTx, yieldCmd) in new[] { (true, false), (false, true) })
        {
            var conn = new YieldingOracleDbConnection { YieldInnerTransaction = yieldTx, YieldCommand = yieldCmd };
            conn.Open();
            DbConnection baseConn = conn;
            var rawTx = (YieldingDbTransaction)conn.BeginTransaction();

            await AssertConfigureAwaitFalseAsync(() => conn.SetTenantVpdContextAsync(rawTx, ctx, setClientIdProperty: true));
            conn.ClientId.Should().Be(tid.Value.ToString());
            await AssertConfigureAwaitFalseAsync(() => conn.ResetTenantVpdContextAsync(rawTx));
            conn.ClientId.Should().BeEmpty();

            await AssertConfigureAwaitFalseAsync(() => baseConn.SetTenantVpdContextAsync(rawTx, ctx, setClientIdProperty: true));
            conn.ClientId.Should().Be(tid.Value.ToString());
            await AssertConfigureAwaitFalseAsync(() => baseConn.ResetTenantVpdContextAsync(rawTx));
            conn.ClientId.Should().BeEmpty();

            conn.ClientId = "preserve-me";
            await AssertConfigureAwaitFalseAsync(() => baseConn.SetTenantVpdContextAsync(rawTx, ctx, setClientIdProperty: false));
            conn.ClientId.Should().Be("preserve-me");

            await AssertConfigureAwaitFalseAsync(() => baseConn.SetTenantVpdIdentifierAsync(rawTx, new string('a', 64), setClientIdProperty: true));
            conn.ClientId.Should().Be(new string('a', 64));

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txCommit = (OracleTenantSessionTransaction)await conn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            var inner = (YieldingDbTransaction)txCommit.InnerTransaction;
            await AssertConfigureAwaitFalseAsync(() => txCommit.CommitAsync());
            conn.ExecutedSql.Count.Should().Be(2);
            conn.ExecutedSql[1].Should().Be("BEGIN DBMS_SESSION.CLEAR_IDENTIFIER; END;");
            await AssertConfigureAwaitFalseAsync(() => txCommit.DisposeAsync().AsTask());
            await txCommit.DisposeAsync();
            inner.DisposeCount.Should().Be(1);
            conn.ExecutedSql.Count.Should().Be(2);

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txRb = await baseConn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            await AssertConfigureAwaitFalseAsync(() => txRb.RollbackAsync());
            conn.ExecutedSql.Count.Should().Be(2, "RollbackAsync must immediately execute CLEAR_IDENTIFIER");
            await txRb.DisposeAsync();
            conn.ExecutedSql.Count.Should().Be(2, "DisposeAsync after RollbackAsync must not re-run CLEAR_IDENTIFIER");

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txDisp = await conn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            await AssertConfigureAwaitFalseAsync(() => txDisp.DisposeAsync().AsTask());
            conn.ExecutedSql.Count.Should().Be(2);
        }

        // Synchronous & non-generic guards, empty TenantId, synchronous resets, cancellation, and exact exception messages
        var closedGuardConn = new YieldingOracleDbConnection();
        DbConnection closedBaseConn = closedGuardConn;
        ((Action)(() => _ = closedBaseConn.BeginTenantTransactionAsync(null!))).Should().Throw<ArgumentNullException>();
        closedGuardConn.State.Should().Be(ConnectionState.Closed, "null tenantContext must be rejected synchronously before opening connection");

        var gConn = new YieldingOracleDbConnection();
        gConn.Open();
        DbConnection bConn = gConn;
        var gTx = (YieldingDbTransaction)gConn.BeginTransaction();

        await ((Func<Task>)(() => ((DbConnection)null!).SetTenantVpdContextAsync(gTx, ctx))).Should().ThrowAsync<ArgumentNullException>();
        await ((Func<Task>)(() => bConn.SetTenantVpdContextAsync(gTx, null!))).Should().ThrowAsync<ArgumentNullException>();
        (await ((Func<Task>)(() => bConn.SetTenantVpdContextAsync(null!, ctx))).Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("Setting Oracle VPD context requires an active transaction*Call BeginTenantTransactionAsync()*");
        (await ((Func<Task>)(() => bConn.SetTenantVpdIdentifierAsync(null!, "id"))).Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("Setting Oracle VPD context requires an active transaction*Call BeginTenantTransactionAsync()*");
        await ((Func<Task>)(() => ((DbConnection)null!).BeginTenantTransactionAsync(ctx))).Should().ThrowAsync<ArgumentNullException>();
        await ((Func<Task>)(() => ((DbConnection)null!).ResetTenantVpdContextAsync())).Should().ThrowAsync<ArgumentNullException>();
        ((Action)(() => ((DbConnection)null!).ResetTenantVpdContext())).Should().Throw<ArgumentNullException>();
        ((Action)(() => ((YieldingOracleDbConnection)null!).ResetTenantVpdContext())).Should().Throw<ArgumentNullException>();

        var emptyTenantInfo = Substitute.For<ITenantInfo>();
        emptyTenantInfo.Id.Returns(TenantId.Empty);
        var emptyCtx = Substitute.For<ITenantContext>();
        emptyCtx.RequiredTenant.Returns(emptyTenantInfo);

        (await ((Func<Task>)(() => bConn.SetTenantVpdContextAsync(gTx, emptyCtx))).Should().ThrowAsync<TenantNotFoundException>())
            .WithMessage("*Tenant identifier is empty*");

        (await ((Func<Task>)(() => bConn.SetTenantVpdIdentifierAsync(gTx, "   "))).Should().ThrowAsync<ArgumentException>())
            .WithMessage("*Oracle CLIENT_IDENTIFIER must not be null or whitespace*");
        (await ((Func<Task>)(() => bConn.SetTenantVpdIdentifierAsync(gTx, new string('x', 65)))).Should().ThrowAsync<ArgumentException>())
            .WithMessage("*exceeds the 64-byte limit*");

        gConn.ClientId = "dirty";
        bConn.ResetTenantVpdContext(gTx);
        gConn.ClientId.Should().BeEmpty();
        gConn.ExecutedSql[^1].Should().Be("BEGIN DBMS_SESSION.CLEAR_IDENTIFIER; END;");

        gConn.ClientId = "dirty2";
        gConn.ResetTenantVpdContext(gTx);
        gConn.ClientId.Should().BeEmpty();

        // Pre-canceled CancellationToken on all 5 async overloads MUST throw before CreateCommand()
        var cancelConn = new YieldingOracleDbConnection();
        cancelConn.Open();
        DbConnection cancelBase = cancelConn;
        var cancelTx = (YieldingDbTransaction)cancelConn.BeginTransaction();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await ((Func<Task>)(() => cancelConn.SetTenantVpdContextAsync(cancelTx, ctx, cancellationToken: cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => cancelBase.SetTenantVpdContextAsync(cancelTx, ctx, cancellationToken: cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => cancelBase.SetTenantVpdIdentifierAsync(cancelTx, "abc", cancellationToken: cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => cancelConn.ResetTenantVpdContextAsync(cancelTx, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => cancelBase.ResetTenantVpdContextAsync(cancelTx, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        cancelConn.CreateCommandCount.Should().Be(0);

        var cRuns = 0;
        using (var stx = new OracleTenantSessionTransaction(gTx, gConn, _ => Task.CompletedTask, _ => cRuns++))
        {
            stx.Commit();
            cRuns.Should().Be(1);
        }
        cRuns.Should().Be(1);

        var rRuns = 0;
        using (var rtx = new OracleTenantSessionTransaction(new YieldingDbTransaction(gConn, IsolationLevel.ReadCommitted), gConn, _ => Task.CompletedTask, _ => rRuns++))
        {
            rtx.Rollback();
            rRuns.Should().Be(1);
        }
        rRuns.Should().Be(1);

        var severConn = new YieldingOracleDbConnection();
        severConn.Open();
        var severTx = new OracleTenantSessionTransaction(
            new YieldingDbTransaction(severConn, IsolationLevel.ReadCommitted),
            severConn,
            _ => Task.FromException(new InvalidOperationException("fail")));
        await severTx.DisposeAsync();
        severConn.CloseCount.Should().BeGreaterThanOrEqualTo(1);
        severConn.DisposeCount.Should().Be(1);

        var closedConn = new YieldingOracleDbConnection();
        var closedRuns = 0;
        var closedTx = new OracleTenantSessionTransaction(
            new YieldingDbTransaction(closedConn, IsolationLevel.ReadCommitted),
            closedConn,
            _ => { closedRuns++; return Task.CompletedTask; });
        await closedTx.DisposeAsync();
        closedRuns.Should().Be(0);

        using var realOracle = new OracleConnection("Data Source=localhost/XE;Pooling=true");
        OracleTenantSessionTransaction.EvictDriverPoolIfApplicable(realOracle);
        OracleTenantSessionTransaction.EvictDriverPoolIfApplicable(closedConn);
    }
}
