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
using MySqlConnector;
using Xunit;

namespace EricksonLopez.MultiTenancy.MariaDb.Tests;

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

    private sealed class YieldingDbCommand(YieldingDbConnection conn) : DbCommand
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

    private sealed class YieldingDbTransaction(YieldingDbConnection conn, IsolationLevel level) : DbTransaction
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

    private sealed class YieldingDbConnection : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        public bool YieldInnerTransaction { get; set; } = true;
        public bool YieldCommand { get; set; } = true;
        public List<string> ExecutedSql { get; } = [];
        public int CreateCommandCount { get; private set; }
        public int CloseCount { get; private set; }
        public int DisposeCount { get; private set; }
        [AllowNull] public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "FakeMariaDb";
        public override string DataSource => "localhost";
        public override string ServerVersion => "11.4";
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
    public async Task ConfigureAwaitFalse_ImmediateResetOnCommitRollback_DoubleDispose_And_PoolEviction_KillAllMutants()
    {
        var ctx = new TenantContextBuilder().WithId(TenantId.NewId()).WithName("acme").BuildContext();

        foreach (var (yieldTx, yieldCmd) in new[] { (true, false), (false, true) })
        {
            var conn = new YieldingDbConnection { YieldInnerTransaction = yieldTx, YieldCommand = yieldCmd };
            conn.Open();
            var rawTx = (YieldingDbTransaction)conn.BeginTransaction();

            conn.ExecutedSql.Clear();
            await AssertConfigureAwaitFalseAsync(() => conn.SetTenantSessionVariableAsync(rawTx, ctx, "custom_var"));
            conn.ExecutedSql.Count.Should().Be(1);
            await AssertConfigureAwaitFalseAsync(() => conn.ResetTenantSessionVariableAsync(rawTx, "custom_var"));
            conn.ExecutedSql.Count.Should().Be(2);

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txCommit = (MariaDbTenantSessionTransaction)await conn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            var inner = (YieldingDbTransaction)txCommit.InnerTransaction;
            await AssertConfigureAwaitFalseAsync(() => txCommit.CommitAsync());
            conn.ExecutedSql.Count.Should().Be(2);
            await AssertConfigureAwaitFalseAsync(() => txCommit.DisposeAsync().AsTask());
            await txCommit.DisposeAsync();
            inner.DisposeCount.Should().Be(1);
            conn.ExecutedSql.Count.Should().Be(2);

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txRb = await conn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            await AssertConfigureAwaitFalseAsync(() => txRb.RollbackAsync());
            conn.ExecutedSql.Count.Should().Be(2);
            await txRb.DisposeAsync();
            conn.ExecutedSql.Count.Should().Be(2);

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txDisp = await conn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            await AssertConfigureAwaitFalseAsync(() => txDisp.DisposeAsync().AsTask());
            conn.ExecutedSql.Count.Should().Be(2);
        }

        var syncConn = new YieldingDbConnection();
        syncConn.Open();
        var syncInner = (YieldingDbTransaction)syncConn.BeginTransaction();
        var cCount = 0;
        using (var tx1 = new MariaDbTenantSessionTransaction(syncInner, syncConn, _ => Task.CompletedTask, _ => cCount++))
        {
            tx1.Commit();
            cCount.Should().Be(1);
        }
        cCount.Should().Be(1);

        var rCount = 0;
        using (var tx2 = new MariaDbTenantSessionTransaction(new YieldingDbTransaction(syncConn, IsolationLevel.ReadCommitted), syncConn, _ => Task.CompletedTask, _ => rCount++))
        {
            tx2.Rollback();
            rCount.Should().Be(1);
        }
        rCount.Should().Be(1);

        syncConn.ResetTenantSessionVariable(syncInner, "app_tenant_id");
        syncConn.ExecutedSql[^1].Should().Be("SET @app_tenant_id = NULL;");

        var cancelConn = new YieldingDbConnection();
        cancelConn.Open();
        var cancelTx = (YieldingDbTransaction)cancelConn.BeginTransaction();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await ((Func<Task>)(() => cancelConn.SetTenantSessionVariableAsync(cancelTx, ctx, cancellationToken: cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => cancelConn.ResetTenantSessionVariableAsync(cancelTx, cancellationToken: cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        cancelConn.CreateCommandCount.Should().Be(0);

        var severConn = new YieldingDbConnection();
        severConn.Open();
        var severTx = new MariaDbTenantSessionTransaction(
            new YieldingDbTransaction(severConn, IsolationLevel.ReadCommitted),
            severConn,
            _ => Task.FromException(new InvalidOperationException("fail")));
        await severTx.DisposeAsync();
        severConn.CloseCount.Should().BeGreaterThanOrEqualTo(1);
        severConn.DisposeCount.Should().Be(1);

        var closedConn = new YieldingDbConnection();
        var closedRuns = 0;
        using (new MariaDbTenantSessionTransaction(new YieldingDbTransaction(closedConn, IsolationLevel.ReadCommitted), closedConn, _ => { closedRuns++; return Task.CompletedTask; }))
        {
        }
        closedRuns.Should().Be(0);

        using var realMySql = new MySqlConnection("Server=localhost;Database=test;Pooling=true");
        MariaDbTenantSessionTransaction.EvictDriverPoolIfApplicable(realMySql);
        MariaDbTenantSessionTransaction.EvictDriverPoolIfApplicable(closedConn);
    }
}
