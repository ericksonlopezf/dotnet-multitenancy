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
using Microsoft.Data.SqlClient;
using Xunit;

namespace EricksonLopez.MultiTenancy.SqlServer.Tests;

public sealed class MutationHardeningTests
{
    private sealed class RejectingSynchronizationContext : SynchronizationContext
    {
        private int _postCount;
        public string? LastPostStack { get; private set; }
        public int PostCount => Volatile.Read(ref _postCount);

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _postCount);
            LastPostStack = Environment.StackTrace;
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
        public IReadOnlyList<DbParameter> Items => _items;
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

        public override int ExecuteNonQuery()
        {
            conn.ExecutedSql.Add(CommandText);
            conn.LastParameters = [.. _parameters.Items];
            return 1;
        }

        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        {
            // Deliberately do NOT check cancellationToken here so library pre-flight ThrowIfCancellationRequested() is tested directly!
            conn.ExecutedSql.Add(CommandText);
            conn.LastParameters = [.. _parameters.Items];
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
        public int CommitCount { get; private set; }
        public int RollbackCount { get; private set; }
        public int DisposeCount { get; private set; }
        public override IsolationLevel IsolationLevel => level;
        protected override DbConnection DbConnection => conn;
        public override void Commit() => CommitCount++;

        public override Task CommitAsync(CancellationToken cancellationToken = default)
        {
            CommitCount++;
            if (!conn.YieldInnerTransaction)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ThreadPool.QueueUserWorkItem(_ => tcs.SetResult());
            return tcs.Task;
        }

        public override void Rollback() => RollbackCount++;

        public override Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            RollbackCount++;
            if (!conn.YieldInnerTransaction)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ThreadPool.QueueUserWorkItem(_ => tcs.SetResult());
            return tcs.Task;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { DisposeCount++; }
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => base.DisposeAsync();
    }

    private sealed class YieldingDbConnection : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        public bool YieldInnerTransaction { get; set; } = true;
        public bool YieldCommand { get; set; } = true;
        public List<string> ExecutedSql { get; } = [];
        public IReadOnlyList<DbParameter> LastParameters { get; set; } = [];
        public int CreateCommandCount { get; private set; }
        public int CloseCount { get; private set; }
        public int DisposeCount { get; private set; }
        [AllowNull] public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "FakeSql";
        public override string DataSource => "localhost";
        public override string ServerVersion => "16.0";
        public override ConnectionState State => _state;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() { CloseCount++; _state = ConnectionState.Closed; }
        public override void Open() => _state = ConnectionState.Open;
        public override Task OpenAsync(CancellationToken cancellationToken)
        {
            _state = ConnectionState.Open;
            return Task.CompletedTask;
        }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new YieldingDbTransaction(this, isolationLevel);
        protected override ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken) =>
            ValueTask.FromResult<DbTransaction>(new YieldingDbTransaction(this, isolationLevel));

        protected override DbCommand CreateDbCommand()
        {
            CreateCommandCount++;
            return new YieldingDbCommand(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { DisposeCount++; _state = ConnectionState.Closed; }
            base.Dispose(disposing);
        }
    }

    private static async Task AssertConfigureAwaitFalseAsync(Func<Task> action)
    {
        var syncCtx = new RejectingSynchronizationContext();
        var prev = SynchronizationContext.Current;
        Task pending;
        SynchronizationContext.SetSynchronizationContext(syncCtx);
        try
        {
            pending = action();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prev);
        }

        await pending.ConfigureAwait(false);
        syncCtx.PostCount.Should().Be(0, $"library async continuations must always use ConfigureAwait(false), stack: {syncCtx.LastPostStack}");
    }

    [Fact]
    public async Task ConfigureAwaitFalse_ImmediateResetOnCommitRollback_DoubleDispose_And_PoolEviction_KillAllMutants()
    {
        var tid = TenantId.NewId();
        var ctx = new TenantContextBuilder().WithId(tid).WithName("acme").BuildContext();

        // Test both (YieldInnerTransaction=true, YieldCommand=false) AND (YieldInnerTransaction=false, YieldCommand=true)
        // so EVERY awaited call inside CommitAsync, RollbackAsync, DisposeAsync, SetTenantSessionContextAsync, and ResetTenantSessionContextAsync
        // suspends directly from the RejectingSynchronizationContext stack frame!
        foreach (var (yieldTx, yieldCmd) in new[] { (true, false), (false, true) })
        {
            var conn = new YieldingDbConnection { YieldInnerTransaction = yieldTx, YieldCommand = yieldCmd };
            conn.Open();
            var rawTx = (YieldingDbTransaction)conn.BeginTransaction();

            conn.ExecutedSql.Clear();
            await AssertConfigureAwaitFalseAsync(() => conn.SetTenantSessionContextAsync(rawTx, ctx, "custom_key", readOnly: true));
            conn.ExecutedSql.Count.Should().Be(1);
            await AssertConfigureAwaitFalseAsync(() => conn.ResetTenantSessionContextAsync(rawTx, "custom_key"));
            conn.ExecutedSql.Count.Should().Be(2);

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txCommit = (TenantSessionTransaction)await conn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            var innerCommit = (YieldingDbTransaction)txCommit.InnerTransaction;
            await AssertConfigureAwaitFalseAsync(() => txCommit.CommitAsync());
            conn.ExecutedSql.Count.Should().Be(2);
            await AssertConfigureAwaitFalseAsync(() => txCommit.DisposeAsync().AsTask());
            await txCommit.DisposeAsync();
            innerCommit.DisposeCount.Should().Be(1);
            conn.ExecutedSql.Count.Should().Be(2);

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txRollback = (TenantSessionTransaction)await conn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            await AssertConfigureAwaitFalseAsync(() => txRollback.RollbackAsync());
            conn.ExecutedSql.Count.Should().Be(2);
            await txRollback.DisposeAsync();
            conn.ExecutedSql.Count.Should().Be(2);

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txDispose = await conn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            await AssertConfigureAwaitFalseAsync(() => txDispose.DisposeAsync().AsTask());
            conn.ExecutedSql.Count.Should().Be(2);
        }

        // Synchronous Commit, Rollback, ResetTenantSessionContext parameter check, pre-flight cancellation, and SeverConnection
        var syncConn = new YieldingDbConnection();
        syncConn.Open();
        var syncInner = (YieldingDbTransaction)syncConn.BeginTransaction();
        var syncResets = 0;
        using (var syncTx = new TenantSessionTransaction(syncInner, syncConn, _ => Task.CompletedTask, _ => syncResets++))
        {
            syncTx.Commit();
            syncResets.Should().Be(1);
        }
        syncResets.Should().Be(1);

        var syncInner2 = (YieldingDbTransaction)syncConn.BeginTransaction();
        var rbResets = 0;
        using (var rbTx = new TenantSessionTransaction(syncInner2, syncConn, _ => Task.CompletedTask, _ => rbResets++))
        {
            rbTx.Rollback();
            rbResets.Should().Be(1);
        }
        rbResets.Should().Be(1);

        syncConn.ResetTenantSessionContext(syncInner2, "tenant_id_sync");
        syncConn.ExecutedSql[^1].Should().Be("EXEC sp_set_session_context @key = @Key, @value = NULL, @read_only = 0;");
        syncConn.LastParameters.Should().ContainSingle(p => p.ParameterName == "Key" && Equals(p.Value, "tenant_id_sync"));

        ((Action)(() => syncConn.ResetTenantSessionContext(sessionKey: "   ")))
            .Should().Throw<ArgumentException>().WithMessage("*Session key name must not be null or whitespace*");
        (await ((Func<Task>)(() => syncConn.BeginTenantTransactionAsync(ctx, readOnly: true)))
            .Should().ThrowAsync<ArgumentException>()).WithMessage("*readOnly cannot be true on BeginTenantTransactionAsync*");
        (await ((Func<Task>)(() => syncConn.BeginTenantTransactionAsync(ctx, sessionKey: " ")))
            .Should().ThrowAsync<ArgumentException>()).WithMessage("*Session key name must not be null or whitespace*");

        var cancelConn = new YieldingDbConnection();
        cancelConn.Open();
        var cancelTx = (YieldingDbTransaction)cancelConn.BeginTransaction();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await ((Func<Task>)(() => cancelConn.SetTenantSessionContextAsync(cancelTx, ctx, cancellationToken: cts.Token)))
            .Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => cancelConn.ResetTenantSessionContextAsync(cancelTx, cancellationToken: cts.Token)))
            .Should().ThrowAsync<OperationCanceledException>();
        cancelConn.CreateCommandCount.Should().Be(0, "pre-canceled token must abort before CreateCommand()");

        // SeverConnection closes, disposes, and evicts driver pool when reset fails (both sync and async)
        var severConnAsync = new YieldingDbConnection();
        severConnAsync.Open();
        var severTxAsync = new TenantSessionTransaction(
            new YieldingDbTransaction(severConnAsync, IsolationLevel.ReadCommitted),
            severConnAsync,
            _ => Task.FromException(new InvalidOperationException("reset-fail")));
        await severTxAsync.DisposeAsync();
        severConnAsync.CloseCount.Should().BeGreaterThanOrEqualTo(1);
        severConnAsync.DisposeCount.Should().Be(1);

        var closedConn = new YieldingDbConnection();
        var closedRuns = 0;
        var closedTx = new TenantSessionTransaction(
            new YieldingDbTransaction(closedConn, IsolationLevel.ReadCommitted),
            closedConn,
            _ => { closedRuns++; return Task.CompletedTask; });
        await closedTx.DisposeAsync();
        closedRuns.Should().Be(0);

        using var realSqlConn = new SqlConnection("Data Source=localhost;Initial Catalog=tempdb;Pooling=true");
        TenantSessionTransaction.EvictDriverPoolIfApplicable(realSqlConn);
        TenantSessionTransaction.EvictDriverPoolIfApplicable(closedConn);
    }
}
