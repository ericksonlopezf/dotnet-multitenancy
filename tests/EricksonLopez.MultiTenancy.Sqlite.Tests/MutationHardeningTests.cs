// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Testing;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.Sqlite.Tests;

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
        public int CommitCount { get; private set; }
        public int RollbackCount { get; private set; }
        public bool ThrowOnRollback { get; init; }
        public int DisposeCount { get; private set; }
        public override IsolationLevel IsolationLevel => level;
        protected override DbConnection DbConnection => conn;
        public override void Commit() => CommitCount++;
        public override Task CommitAsync(CancellationToken cancellationToken = default)
        {
            CommitCount++;
            if (!conn.YieldInnerTransaction) { return Task.CompletedTask; }
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ThreadPool.QueueUserWorkItem(_ => tcs.SetResult());
            return tcs.Task;
        }
        public override void Rollback()
        {
            RollbackCount++;
            if (ThrowOnRollback) { throw new InvalidOperationException("rb-fail"); }
        }
        public override Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            RollbackCount++;
            if (ThrowOnRollback) { return Task.FromException(new InvalidOperationException("rb-async-fail")); }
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
        public override string Database => "main";
        public override string DataSource => ":memory:";
        public override string ServerVersion => "3.45";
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
    public async Task SqliteFactory_AllReservedDevices_UriBoundaries_RootEscape_And_SessionTransactionConfigureAwait_KillAllMutants()
    {
        var tid = TenantId.NewId();
        var validTenant = new TenantInfo(tid, "acme");
        var rootDir = Path.Combine(Path.GetTempPath(), "elmt-sqlite-mut-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1. All 22 Windows reserved device names + empty TenantId message
            string[] reservedNames =
            [
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            ];
            var nameFactory = new SqliteTenantConnectionFactory($"Data Source={rootDir}/{{Name}}.db");
            foreach (var dev in reservedNames)
            {
                var devTenant = new TenantInfo(tid, dev);
                ((Action)(() => nameFactory.BuildConnectionString(devTenant)))
                    .Should().Throw<ArgumentException>().WithMessage("*invalid path characters or directory traversal*");
            }

            var emptyIdTenant = Substitute.For<ITenantInfo>();
            emptyIdTenant.Id.Returns(TenantId.Empty);
            ((Action)(() => nameFactory.BuildConnectionString(emptyIdTenant)))
                .Should().Throw<TenantNotFoundException>().WithMessage("Tenant identifier cannot be empty when resolving a SQLite connection string.");

            // 2. Inactive tenant, {TenantId} template root enforcement, invalid template paramName, Mode=Memory without DataSource, and empty-DataSource non-memory connection
            var inactiveTenant = new TenantInfo(tid, "acme", isActive: false);
            ((Action)(() => nameFactory.BuildConnectionString(inactiveTenant)))
                .Should().Throw<TenantInactiveException>().WithMessage("*inactive*");

            var idRootFactory = new SqliteTenantConnectionFactory($"Data Source={rootDir}/{{TenantId}}.db");
            var escapingPath = Path.Combine(Path.GetTempPath(), "escaped-outside.db");
            var escapingTenant = new TenantInfo(tid, "acme", isActive: true, connectionString: $"Data Source={escapingPath}");
            ((Action)(() => idRootFactory.BuildConnectionString(escapingTenant)))
                .Should().Throw<ArgumentException>().WithMessage("*escapes the configured template root directory*");

            var badTemplateFactory = new SqliteTenantConnectionFactory("Data Source=sub/../bad/{Name}.db");
            ((Action)(() => badTemplateFactory.BuildConnectionString(validTenant)))
                .Should().Throw<ArgumentException>().Which.ParamName.Should().Be("connectionStringTemplate");

            var modeMemoryFactory = new SqliteTenantConnectionFactory("Mode=Memory");
            modeMemoryFactory.BuildConnectionString(validTenant).Should().Be("Mode=Memory");

            var emptyDsTemplateFactory = new SqliteTenantConnectionFactory("Cache=Private", cs => new YieldingDbConnection { ConnectionString = cs });
            var explicitValidTenant = new TenantInfo(tid, "acme", isActive: true, connectionString: $"Data Source={rootDir}/explicit.db");
            using (var emptyDsConn = emptyDsTemplateFactory.CreateConnection(explicitValidTenant))
            {
                emptyDsConn.ConnectionString.Should().Contain("explicit.db");
            }

            var explicitEmptyDsTenant = new TenantInfo(tid, "acme", isActive: true, connectionString: "Cache=Private");
            ((Action)(() => emptyDsTemplateFactory.BuildConnectionString(explicitEmptyDsTenant)))
                .Should().Throw<ArgumentException>().WithMessage("*SQLite Data Source path must not be empty*");

            // Placeholder outside DataSource & unexpanded placeholder
            var outsidePlaceholderFactory = new SqliteTenantConnectionFactory($"Data Source={rootDir}/t.db;Password={{Name}}");
            ((Action)(() => outsidePlaceholderFactory.BuildConnectionString(validTenant)))
                .Should().Throw<ArgumentException>().WithMessage("*only permitted inside the Data Source property*");

            var unexpandedAtZeroFactory = new SqliteTenantConnectionFactory("Data Source={Unknown}.db");
            ((Action)(() => unexpandedAtZeroFactory.BuildConnectionString(validTenant)))
                .Should().Throw<ArgumentException>().WithMessage("*unexpanded placeholder tokens*");

            if (OperatingSystem.IsWindows())
            {
                var upperRootChild = Path.Combine(rootDir.ToUpperInvariant(), "inside.db");
                var caseVariantTenant = new TenantInfo(tid, "acme", isActive: true, connectionString: $"Data Source={upperRootChild}");
                nameFactory.BuildConnectionString(caseVariantTenant).Should().Contain("inside.db");
            }

            // 3. NormalizeAndValidateDataSourcePath boundaries
            ((Action)(() => SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath("   ", "ds")))
                .Should().Throw<ArgumentException>().WithMessage("*SQLite Data Source path must not be empty*");
            ((Action)(() => SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath("file:?mode=rwc", "ds")))
                .Should().Throw<ArgumentException>().WithMessage("*SQLite Data Source path must not be empty*");
            ((Action)(() => SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath("file://localhost", "ds")))
                .Should().Throw<ArgumentException>().WithMessage("*SQLite Data Source path must not be empty*");
            SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath("file:///C:", "ds").Should().Be("C:");
            ((Action)(() => SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath("//server/share/x.db", "ds")))
                .Should().Throw<ArgumentException>().WithMessage("*UNC network paths are prohibited*");
            ((Action)(() => SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath(@"\\server\share\x.db", "ds")))
                .Should().Throw<ArgumentException>().WithMessage("*UNC network paths are prohibited*");
            ((Action)(() => SqliteTenantConnectionFactory.NormalizeAndValidateDataSourcePath("sub/../x.db", "ds")))
                .Should().Throw<ArgumentException>().WithMessage("*Directory traversal ('..') segments are prohibited*");

            // 4. Bare filename template (including bare "{Name}" and "{TenantId}" without suffix!), CreateConnection directory creation, default SqliteConnection factory, and "./file.db" directory="."
            new SqliteTenantConnectionFactory("Data Source={Name}").BuildConnectionString(validTenant).Should().Be("Data Source=acme");
            new SqliteTenantConnectionFactory("Data Source={TenantId}").BuildConnectionString(validTenant).Should().Be($"Data Source={tid.Value}");

            var bareFileFactory = new SqliteTenantConnectionFactory("Data Source=bare_{Name}.db", cs => new YieldingDbConnection { ConnectionString = cs });
            using (var bareConn = bareFileFactory.CreateConnection(validTenant))
            {
                bareConn.ConnectionString.Should().Be("Data Source=bare_acme.db");
            }

            var dotDirFactory = new SqliteTenantConnectionFactory("Data Source=./dot_{Name}.db", cs => new YieldingDbConnection { ConnectionString = cs });
            using (var dotConn = dotDirFactory.CreateConnection(validTenant))
            {
                dotConn.ConnectionString.Should().Be("Data Source=./dot_acme.db");
            }

            var customCreated = false;
            var dirCreateFactory = new SqliteTenantConnectionFactory(
                $"Data Source={rootDir}/nested/sub/{{Name}}.db",
                cs => { customCreated = true; return new YieldingDbConnection { ConnectionString = cs }; });
            using (var created = dirCreateFactory.CreateConnection(validTenant))
            {
                customCreated.Should().BeTrue();
                Directory.Exists(Path.Combine(rootDir, "nested", "sub")).Should().BeTrue();
            }

            var defaultSqliteConnFactory = new SqliteTenantConnectionFactory($"Data Source={rootDir}/real_{{Name}}.db");
            using (var realSqliteConn = defaultSqliteConnFactory.CreateConnection(validTenant))
            {
                realSqliteConn.Should().BeOfType<Microsoft.Data.Sqlite.SqliteConnection>();
            }
        }
        finally
        {
            if (Directory.Exists(rootDir))
            {
                Directory.Delete(rootDir, recursive: true);
            }
        }

        // 5. ConfigureAwait(false), Commit/Rollback immediate reset, Rollback failure still resets, double DisposeAsync, pre-flight cancellation, and SeverConnection
        var ctx = new TenantContextBuilder().WithId(tid).WithName("acme").BuildContext();

        foreach (var (yieldTx, yieldCmd) in new[] { (true, false), (false, true) })
        {
            var conn = new YieldingDbConnection { YieldInnerTransaction = yieldTx, YieldCommand = yieldCmd };
            conn.Open();
            var rawTx = (YieldingDbTransaction)conn.BeginTransaction();

            conn.ExecutedSql.Clear();
            await AssertConfigureAwaitFalseAsync(() => conn.SetTenantContextAsync(ctx, rawTx));
            conn.ExecutedSql.Count.Should().Be(1);
            await AssertConfigureAwaitFalseAsync(() => conn.ResetTenantContextAsync(rawTx));
            conn.ExecutedSql.Count.Should().Be(2);

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txCommit = (SqliteTenantSessionTransaction)await conn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            var inner = (YieldingDbTransaction)txCommit.InnerTransaction;
            await AssertConfigureAwaitFalseAsync(() => txCommit.CommitAsync());
            inner.CommitCount.Should().Be(1);
            conn.ExecutedSql.Count.Should().Be(2);
            await AssertConfigureAwaitFalseAsync(() => txCommit.DisposeAsync().AsTask());
            await txCommit.DisposeAsync();
            inner.DisposeCount.Should().Be(1);
            conn.ExecutedSql.Count.Should().Be(2);

            conn.ExecutedSql.Clear();
            conn.YieldCommand = false;
            var txRb = (SqliteTenantSessionTransaction)await conn.BeginTenantTransactionAsync(ctx);
            conn.YieldCommand = yieldCmd;
            var innerRb = (YieldingDbTransaction)txRb.InnerTransaction;
            await AssertConfigureAwaitFalseAsync(() => txRb.RollbackAsync());
            innerRb.RollbackCount.Should().Be(1);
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
        var syncResetCount = 0;
        using (var stx = new SqliteTenantSessionTransaction(syncInner, syncConn, _ => Task.CompletedTask, _ => syncResetCount++))
        {
            stx.Commit();
            syncInner.CommitCount.Should().Be(1);
            syncResetCount.Should().Be(1);
            stx.Dispose();
        }
        syncInner.DisposeCount.Should().Be(1);
        syncResetCount.Should().Be(1);

        // NoSynchronizationContextScope clears SynchronizationContext during sync fallback and restores it afterwards
        var guardSyncCtx = new RejectingSynchronizationContext();
        var priorCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(guardSyncCtx);
        try
        {
            SynchronizationContext? insideCtx = guardSyncCtx;
            using (new SqliteTenantSessionTransaction(
                new YieldingDbTransaction(syncConn, IsolationLevel.ReadCommitted),
                syncConn,
                _ => { insideCtx = SynchronizationContext.Current; return Task.CompletedTask; }))
            {
            }
            insideCtx.Should().BeNull();
            SynchronizationContext.Current.Should().BeSameAs(guardSyncCtx);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(priorCtx);
        }

        var syncInnerRb = (YieldingDbTransaction)syncConn.BeginTransaction();
        var rbCount = 0;
        using (var rtx = new SqliteTenantSessionTransaction(syncInnerRb, syncConn, _ => Task.CompletedTask, _ => rbCount++))
        {
            rtx.Rollback();
            syncInnerRb.RollbackCount.Should().Be(1);
            rbCount.Should().Be(1);
        }
        rbCount.Should().Be(1);

        // Throwing RollbackAsync defers reset safely to DisposeAsync finally block
        var throwRbConn = new YieldingDbConnection();
        throwRbConn.Open();
        var throwRbAsyncResets = 0;
        var throwRbTx = new SqliteTenantSessionTransaction(
            new YieldingDbTransaction(throwRbConn, IsolationLevel.ReadCommitted) { ThrowOnRollback = true },
            throwRbConn,
            _ => { throwRbAsyncResets++; return Task.CompletedTask; });
        await ((Func<Task>)(() => throwRbTx.RollbackAsync())).Should().ThrowAsync<InvalidOperationException>();
        throwRbAsyncResets.Should().Be(0);
        await throwRbTx.DisposeAsync();
        throwRbAsyncResets.Should().Be(1);

        syncConn.ResetTenantContext(syncInnerRb);
        syncConn.ExecutedSql[^1].Should().Contain("DROP TABLE IF EXISTS temp._current_tenant");

        var cancelConn = new YieldingDbConnection();
        cancelConn.Open();
        var cancelTx = (YieldingDbTransaction)cancelConn.BeginTransaction();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await ((Func<Task>)(() => cancelConn.SetTenantContextAsync(ctx, cancelTx, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => cancelConn.ResetTenantContextAsync(cancelTx, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        cancelConn.CreateCommandCount.Should().Be(0);

        var severConn = new YieldingDbConnection();
        severConn.Open();
        var severTx = new SqliteTenantSessionTransaction(
            new YieldingDbTransaction(severConn, IsolationLevel.ReadCommitted),
            severConn,
            _ => Task.FromException(new InvalidOperationException("fail")));
        await severTx.DisposeAsync();
        severConn.CloseCount.Should().BeGreaterThanOrEqualTo(1);
        severConn.DisposeCount.Should().Be(1);

        var severSyncConn = new YieldingDbConnection();
        severSyncConn.Open();
        using (var severSyncTx = new SqliteTenantSessionTransaction(
            new YieldingDbTransaction(severSyncConn, IsolationLevel.ReadCommitted),
            severSyncConn,
            _ => Task.CompletedTask,
            _ => throw new InvalidOperationException("sync-reset-fail")))
        {
        }
        severSyncConn.CloseCount.Should().BeGreaterThanOrEqualTo(1);
        severSyncConn.DisposeCount.Should().Be(1);

        var closedConn = new YieldingDbConnection();
        var closedRuns = 0;
        var closedTx = new SqliteTenantSessionTransaction(
            new YieldingDbTransaction(closedConn, IsolationLevel.ReadCommitted),
            closedConn,
            _ => { closedRuns++; return Task.CompletedTask; });
        await closedTx.DisposeAsync();
        closedRuns.Should().Be(0);
    }
}
