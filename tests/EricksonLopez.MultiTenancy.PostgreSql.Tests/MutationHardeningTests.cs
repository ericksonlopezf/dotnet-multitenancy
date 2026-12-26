// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Dapper;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Testing;
using Npgsql;
using Xunit;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

public sealed class MutationHardeningTests
{
    private static readonly Guid TidGuid = Guid.Parse("11111111-2222-7333-8444-555555555555");
    private static readonly TenantId Tid = new(TidGuid);
    private static readonly Guid CidGuid = Guid.Parse("22222222-3333-7444-8555-666666666666");
    private static readonly Guid Bid1Guid = Guid.Parse("33333333-4444-7555-8666-777777777777");
    private static readonly Guid Bid2Guid = Guid.Parse("44444444-5555-7666-8777-888888888888");
    private static readonly Guid UidGuid = Guid.Parse("55555555-6666-7777-8888-999999999999");
    private static readonly Guid SpGuid = Guid.Parse("66666666-7777-7888-8999-aaaaaaaaaaaa");

    private sealed class DeadlockingSyncContext : SynchronizationContext
    {
        private static readonly AsyncLocal<DeadlockingSyncContext?> Active = new();
        private readonly int _phase;
        private readonly int _modulus;
        private int _step;

        private DeadlockingSyncContext(int phase, int modulus)
        {
            _phase = phase;
            _modulus = modulus;
        }

        public System.Collections.Concurrent.ConcurrentBag<string> ProductionCaptures { get; } = [];

        public static Task YieldAsync()
        {
            var current = Active.Value;
            if (current is null)
            {
                var tcsDefault = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ThreadPool.QueueUserWorkItem(static s => ((TaskCompletionSource)s!).TrySetResult(), tcsDefault);
                return tcsDefault.Task;
            }

            var idx = Interlocked.Increment(ref current._step) - 1;
            if ((idx % current._modulus) != current._phase)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ThreadPool.QueueUserWorkItem(static s => ((TaskCompletionSource)s!).TrySetResult(), tcs);
            return tcs.Task;
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            var targetTypeName = (state as Delegate)?.Target?.GetType().FullName
                ?? state?.GetType().FullName
                ?? d.Target?.GetType().FullName
                ?? string.Empty;

            if (targetTypeName.Contains("EricksonLopez.MultiTenancy.", StringComparison.Ordinal) &&
                !targetTypeName.Contains(nameof(MutationHardeningTests), StringComparison.Ordinal) &&
                !targetTypeName.Contains("<StreamMultiPlaneReadOnlyAsync>", StringComparison.Ordinal) &&
                !targetTypeName.Contains("<ExecuteInMultiPlaneReadOnlyTransactionAsync>", StringComparison.Ordinal))
            {
                ProductionCaptures.Add(targetTypeName);
            }

            ThreadPool.QueueUserWorkItem(
                static s =>
                {
                    var (ctx, cb, arg) = ((DeadlockingSyncContext, SendOrPostCallback, object?))s!;
                    var prev = Current;
                    SetSynchronizationContext(ctx);
                    try
                    {
                        cb(arg);
                    }
                    finally
                    {
                        SetSynchronizationContext(prev);
                    }
                },
                (this, d, state));
        }

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("Synchronous Send on DeadlockingSyncContext is prohibited.");

        public static async Task RunAsync(Func<Task> action)
        {
            const int phases = 6;
            for (var phase = 0; phase < phases; phase++)
            {
                var ctx = new DeadlockingSyncContext(phase, phases);
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Active.Value = ctx;
                    var prev = Current;
                    SetSynchronizationContext(ctx);
                    try
                    {
                        action().ContinueWith(
                            t =>
                            {
                                if (t.IsFaulted)
                                {
                                    started.TrySetException(t.Exception!.InnerExceptions);
                                }
                                else if (t.IsCanceled)
                                {
                                    started.TrySetCanceled();
                                }
                                else
                                {
                                    started.TrySetResult();
                                }
                            },
                            TaskScheduler.Default);
                    }
                    catch (Exception ex)
                    {
                        started.TrySetException(ex);
                    }
                    finally
                    {
                        SetSynchronizationContext(prev);
                    }
                });

                await started.Task.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                ctx.ProductionCaptures.Should().BeEmpty($"production async state machines must use ConfigureAwait(false) (phase {phase})");
            }
        }
    }

    private sealed record ExecutedCmdRecord(
        string CommandText,
        int CommandTimeout,
        DbTransaction? Transaction,
        IReadOnlyDictionary<string, object?> Parameters);

    private sealed class StrictYieldingPgConnection : FakeDbConnection
    {
        private ConnectionState _strictState = ConnectionState.Closed;

        public List<ExecutedCmdRecord> Executed { get; } = [];
        public Func<DbCommand, DbDataReader>? ReaderResponder { get; set; }
        public Func<string, Exception?>? CommandFaultInjector { get; set; }
        public bool FailOnOpen { get; set; }
        public int OpenCount { get; private set; }
        public int AsyncDisposeCount { get; private set; }
        public List<StrictYieldingPgTransaction> StrictTransactions { get; } = [];

        public override ConnectionState State => _strictState;

        public override void Open()
        {
            if (FailOnOpen)
            {
                throw new InvalidOperationException("Simulated synchronous Open failure.");
            }

            OpenCount++;
            _strictState = ConnectionState.Open;
            base.Open();
        }

        public override async Task OpenAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            if (FailOnOpen)
            {
                throw new InvalidOperationException("Simulated asynchronous OpenAsync failure.");
            }

            OpenCount++;
            _strictState = ConnectionState.Open;
            await base.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        public override void Close()
        {
            _strictState = ConnectionState.Closed;
            base.Close();
        }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            if (_strictState != ConnectionState.Open)
            {
                throw new InvalidOperationException("Cannot begin transaction on a closed connection.");
            }

            var tx = new StrictYieldingPgTransaction(this, isolationLevel);
            StrictTransactions.Add(tx);
            Transactions.Add(tx);
            return tx;
        }

        protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            return BeginDbTransaction(isolationLevel);
        }

        protected override DbCommand CreateDbCommand()
        {
            var cmd = new StrictYieldingPgCommand(this);
            Commands.Add(cmd);
            return cmd;
        }

        public override async ValueTask DisposeAsync()
        {
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            AsyncDisposeCount++;
            _strictState = ConnectionState.Closed;
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class StrictYieldingPgTransaction : FakeDbTransaction
    {
        public StrictYieldingPgTransaction(DbConnection connection, IsolationLevel isolationLevel)
            : base(connection, isolationLevel)
        {
        }

        public int CommitCount { get; private set; }
        public int RollbackCount { get; private set; }
        public int AsyncDisposeCount { get; private set; }

        public override async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            CommitCount++;
            await base.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        public override async Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            RollbackCount++;
            await base.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }

        public override async ValueTask DisposeAsync()
        {
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            AsyncDisposeCount++;
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class StrictYieldingPgCommand : FakeDbCommand
    {
        private readonly StrictYieldingPgConnection _owner;

        public StrictYieldingPgCommand(StrictYieldingPgConnection owner)
        {
            _owner = owner;
            Connection = owner;
        }

        private void RecordAndValidate()
        {
            if (_owner.State != ConnectionState.Open)
            {
                throw new InvalidOperationException($"Cannot execute SQL on closed connection: {CommandText}");
            }

            var fault = _owner.CommandFaultInjector?.Invoke(CommandText);
            var snapshot = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (DbParameter p in Parameters)
            {
                snapshot[p.ParameterName] = p.Value;
            }

            _owner.Executed.Add(new ExecutedCmdRecord(CommandText, CommandTimeout, Transaction, snapshot));
            if (fault is not null)
            {
                throw fault;
            }
        }

        public override int ExecuteNonQuery()
        {
            RecordAndValidate();
            return 1;
        }

        public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            RecordAndValidate();
            return 1;
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            RecordAndValidate();
            if (_owner.ReaderResponder is not null)
            {
                return _owner.ReaderResponder(this);
            }

            return new YieldingMultiResultReader((["ok"], [["1"]]));
        }

        protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            return ExecuteDbDataReader(behavior);
        }
    }

    private sealed class YieldingMultiResultReader : DbDataReader
    {
        private readonly IReadOnlyList<(string[] Columns, object?[][] Rows)> _sets;
        private readonly int _throwAfterRowInFinalSet;
        private int _setIndex;
        private int _rowIndex = -1;
        private bool _closed;

        public YieldingMultiResultReader(params (string[] Columns, object?[][] Rows)[] sets)
            : this(-1, sets)
        {
        }

        public YieldingMultiResultReader(int throwAfterRowInFinalSet, params (string[] Columns, object?[][] Rows)[] sets)
        {
            _throwAfterRowInFinalSet = throwAfterRowInFinalSet;
            _sets = sets;
        }

        private (string[] Columns, object?[][] Rows) Current => _sets[_setIndex];
        public override int FieldCount => _setIndex < _sets.Count ? Current.Columns.Length : 0;
        public override bool HasRows => _setIndex < _sets.Count && Current.Rows.Length > 0;
        public override bool IsClosed => _closed;
        public override int RecordsAffected => -1;
        public override int Depth => 0;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));

        public override bool Read()
        {
            if (_closed || _setIndex >= _sets.Count)
            {
                return false;
            }

            _rowIndex++;
            if (_throwAfterRowInFinalSet >= 0 && _setIndex == _sets.Count - 1 && _rowIndex >= _throwAfterRowInFinalSet)
            {
                throw new InvalidOperationException("Simulated mid-resultset read failure.");
            }

            return _rowIndex < Current.Rows.Length;
        }

        public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            return Read();
        }

        public override bool NextResult()
        {
            _setIndex++;
            _rowIndex = -1;
            return _setIndex < _sets.Count;
        }

        public override async Task<bool> NextResultAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            return NextResult();
        }

        public override void Close() => _closed = true;
        public override bool IsDBNull(int ordinal) => Current.Rows[_rowIndex][ordinal] is null or DBNull;
        public override object GetValue(int ordinal) => Current.Rows[_rowIndex][ordinal] ?? DBNull.Value;
        public override int GetValues(object[] values)
        {
            var n = Math.Min(values.Length, FieldCount);
            for (var i = 0; i < n; i++)
            {
                values[i] = GetValue(i);
            }

            return n;
        }

        public override string GetName(int ordinal) => Current.Columns[ordinal];
        public override int GetOrdinal(string name) => Array.FindIndex(Current.Columns, c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
        public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;
        public override Type GetFieldType(int ordinal) =>
            _rowIndex >= 0 && _rowIndex < Current.Rows.Length && Current.Rows[_rowIndex][ordinal] is { } v
                ? v.GetType()
                : (Current.Rows.Length > 0 && Current.Rows[0][ordinal] is { } f ? f.GetType() : typeof(string));
        public override bool GetBoolean(int ordinal) => (bool)Current.Rows[_rowIndex][ordinal]!;
        public override byte GetByte(int ordinal) => (byte)Current.Rows[_rowIndex][ordinal]!;
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => 0;
        public override char GetChar(int ordinal) => (char)Current.Rows[_rowIndex][ordinal]!;
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => 0;
        public override Guid GetGuid(int ordinal) => (Guid)Current.Rows[_rowIndex][ordinal]!;
        public override short GetInt16(int ordinal) => (short)Current.Rows[_rowIndex][ordinal]!;
        public override int GetInt32(int ordinal) => Convert.ToInt32(Current.Rows[_rowIndex][ordinal], System.Globalization.CultureInfo.InvariantCulture);
        public override long GetInt64(int ordinal) => Convert.ToInt64(Current.Rows[_rowIndex][ordinal], System.Globalization.CultureInfo.InvariantCulture);
        public override float GetFloat(int ordinal) => (float)Current.Rows[_rowIndex][ordinal]!;
        public override double GetDouble(int ordinal) => (double)Current.Rows[_rowIndex][ordinal]!;
        public override string GetString(int ordinal) => Convert.ToString(Current.Rows[_rowIndex][ordinal], System.Globalization.CultureInfo.InvariantCulture)!;
        public override decimal GetDecimal(int ordinal) => (decimal)Current.Rows[_rowIndex][ordinal]!;
        public override DateTime GetDateTime(int ordinal) => (DateTime)Current.Rows[_rowIndex][ordinal]!;
        public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);
    }

    private sealed class StubOrgCtx : IOrganizationContext
    {
        public ITenantInfo? Tenant { get; init; }
        public bool IsResolved { get; init; } = true;
        public TenantResolutionSource Source => TenantResolutionSource.ExplicitScope;
        public Guid? CompanyId { get; init; }
        public Guid? BranchId { get; init; }
        public IReadOnlyList<Guid> AllowedBranchIds { get; init; } = [];
        public bool AllBranchesAllowed { get; init; }
    }

    private sealed class RoguePlaneCtx : IMultiPlaneContext
    {
        public ExecutionPlane Plane { get; init; }
        public TenantId TenantId { get; init; }
        public Guid? CompanyId { get; init; }
        public Guid? BranchId { get; init; }
        public Guid? UserId { get; init; }
        public Guid? ServicePrincipalId { get; init; }
        public string? CorrelationId { get; init; }
        public bool IsAuthenticated { get; init; } = true;
        public bool IsBackgroundExecution { get; init; }
    }

    [Fact]
    public async Task ConfigureAwaitFalse_And_ClosedConnectionAutoOpen_KillAllAsyncAndStateMutants()
    {
        var tenantCtx = new TenantContextBuilder().WithId(TidGuid).WithName("acme").BuildContext();
        var mpHolding = MultiPlaneExecutionContext.ForHoldingCompany(Tid, CidGuid, userId: UidGuid, branchId: Bid1Guid);
        var mpM2M = MultiPlaneExecutionContext.ForM2M(Tid, SpGuid, companyId: CidGuid);
        var orgCtx = new StubOrgCtx
        {
            Tenant = new TenantInfo(Tid, "acme"),
            CompanyId = CidGuid,
            BranchId = Bid1Guid,
            AllowedBranchIds = [Bid1Guid, Bid2Guid],
            AllBranchesAllowed = false
        };

        await DeadlockingSyncContext.RunAsync(async () =>
        {
            // 1. PostgreSqlRlsExtensions + PostgreSqlTenantSessionContext
            var c1 = new StrictYieldingPgConnection();
            await using (var tx1 = await c1.BeginTenantTransactionAsync(tenantCtx))
            {
                c1.Executed.Count.Should().Be(1);
                await c1.SetTenantRlsContextAsync(tx1, tenantCtx);
                c1.Executed.Count.Should().Be(2);
                await c1.SetDualTenantContextAsync(CidGuid, TidGuid, isLocal: true, transaction: tx1);
                c1.Executed.Count.Should().Be(3);
                await c1.SetRlsBypassContextAsync(bypassRls: true, transaction: tx1);
                c1.Executed.Count.Should().Be(4);
                await c1.SetScopedSessionContextAsync("t-1", null, null, isLocal: true, transaction: tx1);
                c1.Executed.Count.Should().Be(5);
                c1.Executed[^1].Parameters["UserId"].Should().Be(string.Empty);
                c1.Executed[^1].Parameters["SessionId"].Should().Be(string.Empty);
                c1.Executed[^1].CommandText.Should().Contain(", true)");

                var sessCtx = new PostgreSqlTenantSessionContext(failClosed: true);
                await sessCtx.SetSessionContextAsync(c1, TidGuid, CidGuid, isLocal: true, transaction: tx1);
                c1.Executed.Count.Should().Be(6);
                await sessCtx.ResetSessionContextAsync(c1, isLocal: true, transaction: tx1);
                c1.Executed.Count.Should().Be(7);
            }

            var cCompanyClosed = new StrictYieldingPgConnection();
            await cCompanyClosed.SetCompanyRlsContextAsync(CidGuid, isLocal: false, transaction: null);
            cCompanyClosed.OpenCount.Should().Be(1);
            cCompanyClosed.Executed.Count.Should().Be(1);

            var cDualClosed = new StrictYieldingPgConnection();
            await using (var dualTx = await cDualClosed.BeginDualTenantTransactionAsync(CidGuid, TidGuid))
            {
                cDualClosed.OpenCount.Should().Be(1);
                cDualClosed.Executed.Count.Should().Be(1);
                await dualTx.CommitAsync();
            }

            var cBypassClosed = new StrictYieldingPgConnection();
            await cBypassClosed.SetRlsBypassContextAsync(bypassRls: false, transaction: null);
            cBypassClosed.OpenCount.Should().Be(1);
            cBypassClosed.Executed.Count.Should().Be(1);
            await cBypassClosed.ResetRlsSessionContextAsync();
            cBypassClosed.Executed.Count.Should().Be(2);

            var cScopedClosed = new StrictYieldingPgConnection();
            await cScopedClosed.SetScopedSessionContextAsync("t-2", "u-2", "s-2", isLocal: false, transaction: null);
            cScopedClosed.OpenCount.Should().Be(1);
            cScopedClosed.Executed.Single().CommandText.Should().Contain(", false)");

            // 2. PostgreSqlMultiPlaneRlsExtensions (Write vs ReadOnly + Rollback on Apply failure)
            var cMpWrite = new StrictYieldingPgConnection();
            await using (var mpWriteTx = await cMpWrite.BeginMultiPlaneWriteTransactionAsync(mpHolding))
            {
                cMpWrite.OpenCount.Should().Be(1);
                cMpWrite.Executed.Single().CommandText.Should().NotStartWith("SET TRANSACTION READ ONLY;");
                await mpWriteTx.CommitAsync();
            }

            var cMpFail = new StrictYieldingPgConnection
            {
                CommandFaultInjector = sql => sql.Contains("set_config", StringComparison.Ordinal)
                    ? new InvalidOperationException("Simulated set_config failure.")
                    : null
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() => cMpFail.BeginMultiPlaneReadOnlyTransactionAsync(mpHolding));
            cMpFail.StrictTransactions.Single().RollbackCount.Should().Be(1);
            cMpFail.StrictTransactions.Single().AsyncDisposeCount.Should().Be(1);

            // 3. PostgreSqlOrganizationRlsExtensions (SetOrganizationRlsContextAsync, BeginEnterpriseTransactionAsync, Batch + Fallback)
            var cOrg = new StrictYieldingPgConnection();
            await using (var orgTx = await cOrg.BeginEnterpriseTransactionAsync(orgCtx, options: new OrganizationRlsOptions
            {
                MaxAllowedBranchIds = 1,
                EnableTemporaryTableFallback = true,
                StatementTimeout = TimeSpan.FromSeconds(2)
            }))
            {
                cOrg.OpenCount.Should().Be(1);
                cOrg.Executed.Count.Should().BeGreaterThanOrEqualTo(6);

                var beforeBatch = cOrg.Executed.Count;
                await cOrg.SetOrganizationRlsContextBatchAsync(
                    orgTx,
                    orgCtx,
                    new OrganizationRlsOptions { MaxAllowedBranchIds = 2, StatementTimeout = TimeSpan.FromSeconds(3) });
                cOrg.Executed.Count.Should().Be(beforeBatch + 1);

                // Count (2) > MaxAllowedBranchIds (1) delegates to SetOrganizationRlsContextAsync and returns early!
                var beforeFallback = cOrg.Executed.Count;
                await cOrg.SetOrganizationRlsContextBatchAsync(
                    orgTx,
                    orgCtx,
                    new OrganizationRlsOptions { MaxAllowedBranchIds = 1, EnableTemporaryTableFallback = true, StatementTimeout = TimeSpan.Zero });
                cOrg.Executed.Count.Should().BeGreaterThan(beforeFallback + 2);

                // Inline branch list & AllBranchesAllowed branches inside SetOrganizationRlsContextAsync (ConfigureAwait(false))
                await cOrg.SetOrganizationRlsContextAsync(
                    orgTx,
                    orgCtx,
                    new OrganizationRlsOptions { MaxAllowedBranchIds = 5, StatementTimeout = TimeSpan.FromSeconds(1) });
                await cOrg.SetOrganizationRlsContextAsync(
                    orgTx,
                    new StubOrgCtx { Tenant = new TenantInfo(Tid, "acme"), CompanyId = CidGuid, AllBranchesAllowed = true },
                    new OrganizationRlsOptions { MaxAllowedBranchIds = 5, StatementTimeout = TimeSpan.Zero });
            }

            // 4. UnifiedMultiPlaneRlsExtensions (Write vs ReadOnly + VerifyLeastPrivilegeRuntimeRoleAsync)
            var cUniWrite = new StrictYieldingPgConnection();
            var branchAllow = new StubBranchContext { BranchId = Bid1Guid, AllowedBranchIds = [Bid1Guid, Bid2Guid], AllBranchesAllowed = false };
            await cUniWrite.OpenAsync();
            await using (var uniWriteTx = await cUniWrite.BeginTransactionAsync())
            {
                await cUniWrite.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(uniWriteTx, mpHolding, branchAllow);
                cUniWrite.OpenCount.Should().Be(1);
                cUniWrite.Executed.Single().CommandText.Should().NotStartWith("SET TRANSACTION READ ONLY;");
                await cUniWrite.ApplyUnifiedMultiPlaneAndOrgReadOnlyRlsAsync(uniWriteTx, mpM2M, branchContext: null);
                cUniWrite.Executed.Count.Should().Be(2);
                cUniWrite.Executed[^1].CommandText.Should().StartWith("SET TRANSACTION READ ONLY;");
            }

            var cUniRead = new StrictYieldingPgConnection();
            await cUniRead.OpenAsync();
            await using (var uniReadTx = await cUniRead.BeginTransactionAsync())
            {
                await cUniRead.ApplyUnifiedMultiPlaneAndOrgReadOnlyRlsAsync(uniReadTx, mpHolding, branchAllow);
                cUniRead.OpenCount.Should().Be(1);
                cUniRead.Executed.Single().CommandText.Should().StartWith("SET TRANSACTION READ ONLY;");
            }

            var cRoleQuick = new StrictYieldingPgConnection
            {
                ReaderResponder = _ => new YieldingMultiResultReader((["r", "s", "b"], [["app_role", false, false]]))
            };
            await cRoleQuick.VerifyLeastPrivilegeRuntimeRoleAsync();
            cRoleQuick.OpenCount.Should().Be(1);

            // 5. PostgreSqlRlsDiagnostics & PostgreSqlRolePrivilegeVerifier
            var cDiag = new StrictYieldingPgConnection
            {
                ReaderResponder = _ => new YieldingMultiResultReader(
                    (["SchemaName", "TableName", "HasRlsEnabled", "HasForceRlsEnabled", "HasRestrictivePolicy"],
                     [["pg_temp_3", "tmp_t", false, false, false], ["public", "orders", true, true, true]]))
            };
            await PostgreSqlRlsDiagnostics.EnsureStrictRlsCatalogAsync(cDiag);
            cDiag.OpenCount.Should().Be(1);

            var cRoleFull = new StrictYieldingPgConnection
            {
                ReaderResponder = _ => new YieldingMultiResultReader(
                    (["rolsuper", "rolbypassrls", "current_user", "is_member", "session_user", "owns_unforced_tables"],
                     [[false, false, "app_worker", true, "app_worker", false]]))
            };
            var rep = await PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync(
                cRoleFull,
                new PostgreSqlRolePrivilegeOptions { RequiredRoleMembership = "tenant_app_group", CommandTimeoutSeconds = 27 });
            rep.IsCompliant.Should().BeTrue();
            cRoleFull.OpenCount.Should().Be(1);
            cRoleFull.Executed.Single().CommandTimeout.Should().Be(27);
            cRoleFull.Executed.Single().Parameters["RequiredRole"].Should().Be("tenant_app_group");

            // 6. PostgreSqlTenantStore (closed owned vs open unowned, failure dispose, stream)
            string[] cols = ["id", "name", "connection_string", "is_active", "properties"];
            var cStoreOwned = new StrictYieldingPgConnection
            {
                ReaderResponder = _ => new YieldingMultiResultReader((cols, [[TidGuid, "acme", DBNull.Value, true, "{\"Plan\":\"Ent\"}"]]))
            };
            var storeOwned = new PostgreSqlTenantStore<TenantInfo>(() => cStoreOwned);
            (await storeOwned.GetTenantAsync(Tid)).IsSuccess.Should().BeTrue();
            cStoreOwned.OpenCount.Should().Be(1);
            cStoreOwned.AsyncDisposeCount.Should().Be(1);

            var cStoreSlug = new StrictYieldingPgConnection
            {
                ReaderResponder = _ => new YieldingMultiResultReader((cols, [[TidGuid, "acme", DBNull.Value, true, DBNull.Value]]))
            };
            var storeSlug = new PostgreSqlTenantStore<TenantInfo>(() => cStoreSlug);
            (await storeSlug.GetTenantByIdentifierAsync("acme")).IsSuccess.Should().BeTrue();
            cStoreSlug.AsyncDisposeCount.Should().Be(1);

            var cStoreCallerOpen = new StrictYieldingPgConnection
            {
                ReaderResponder = _ => new YieldingMultiResultReader((cols, [[TidGuid, "acme", DBNull.Value, true, DBNull.Value]]))
            };
            cStoreCallerOpen.Open();
            var storeCaller = new PostgreSqlTenantStore<TenantInfo>(() => cStoreCallerOpen);
            (await storeCaller.GetTenantByIdentifierAsync(TidGuid.ToString("D"))).IsSuccess.Should().BeTrue();
            cStoreCallerOpen.AsyncDisposeCount.Should().Be(0, "caller-owned open connection must not be disposed by store");

            var cStoreFailOpen = new StrictYieldingPgConnection { FailOnOpen = true };
            (await new PostgreSqlTenantStore<TenantInfo>(() => cStoreFailOpen).GetTenantAsync(Tid)).IsFailure.Should().BeTrue();
            cStoreFailOpen.AsyncDisposeCount.Should().Be(1);

            var cStoreStream = new StrictYieldingPgConnection
            {
                ReaderResponder = _ => new YieldingMultiResultReader((cols, [[TidGuid, "acme", DBNull.Value, true, DBNull.Value]]))
            };
            ITenantStore untypedStore = new PostgreSqlTenantStore(() => cStoreStream);
            var streamedCount = 0;
            await foreach (var _ in untypedStore.GetAllStreamAsync())
            {
                streamedCount++;
            }

            streamedCount.Should().Be(1);
            cStoreStream.AsyncDisposeCount.Should().Be(1);

            // 7. PostgreSqlReadOnlyRlsBatchExtensions (closed auto-open + success + rollback on fault across all overloads)
            foreach (var mode in new[] { "list", "singleOrDefault", "single", "firstOrDefault", "page" })
            {
                var cRo = new StrictYieldingPgConnection
                {
                    ReaderResponder = _ => mode == "page"
                        ? new YieldingMultiResultReader((["set_config"], [["TENANT"]]), (["cnt"], [[2L]]), (["val"], [[42]]))
                        : new YieldingMultiResultReader((["set_config"], [["TENANT"]]), (["val"], [[42]]))
                };

                if (mode == "list")
                {
                    (await cRo.QueryMultiPlaneReadOnlyAsync<int>(mpHolding, new CommandDefinition("SELECT 42;;;"))).Should().Equal(42);
                }
                else if (mode == "singleOrDefault")
                {
                    (await cRo.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int>(mpHolding, new CommandDefinition("SELECT 42"))).Should().Be(42);
                }
                else if (mode == "single")
                {
                    (await cRo.QuerySingleMultiPlaneReadOnlyAsync<int>(mpHolding, new CommandDefinition("SELECT 42"))).Should().Be(42);
                }
                else if (mode == "firstOrDefault")
                {
                    (await cRo.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(mpHolding, new CommandDefinition("SELECT 42"))).Should().Be(42);
                }
                else
                {
                    var pg = await cRo.QueryPageMultiPlaneReadOnlyAsync<int>(mpHolding, "SELECT COUNT(*) FROM t;", "SELECT 42;");
                    pg.TotalCount.Should().Be(2L);
                    pg.Items.Should().Equal(42);
                }

                cRo.OpenCount.Should().Be(1);

                // Fault path triggers SafeRollbackAbortedConnectionAsync ("ROLLBACK;")
                var cRoFail = new StrictYieldingPgConnection
                {
                    ReaderResponder = _ => new YieldingMultiResultReader(0, (["set_config"], [["TENANT"]]), (["val"], [[42]]))
                };
                cRoFail.Open();

                Func<Task> faultAct = mode switch
                {
                    "list" => () => cRoFail.QueryMultiPlaneReadOnlyAsync<int>(mpHolding, new CommandDefinition("SELECT 42")),
                    "singleOrDefault" => () => cRoFail.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int>(mpHolding, new CommandDefinition("SELECT 42")),
                    "single" => () => cRoFail.QuerySingleMultiPlaneReadOnlyAsync<int>(mpHolding, new CommandDefinition("SELECT 42")),
                    "firstOrDefault" => () => cRoFail.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(mpHolding, new CommandDefinition("SELECT 42")),
                    _ => () => cRoFail.QueryPageMultiPlaneReadOnlyAsync<int>(mpHolding, "SELECT 1", "SELECT 42")
                };

                await Assert.ThrowsAsync<InvalidOperationException>(faultAct);
                cRoFail.Executed[^1].CommandText.Should().Be("ROLLBACK;");
            }

            // ExecuteInMultiPlaneReadOnlyTransactionAsync & StreamMultiPlaneReadOnlyAsync commit + rollback
            var cExecTx = new StrictYieldingPgConnection();
            var execVal = await cExecTx.ExecuteInMultiPlaneReadOnlyTransactionAsync(mpHolding, async (_, _, _) =>
            {
                await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
                return 99;
            });
            execVal.Should().Be(99);
            cExecTx.StrictTransactions.Single().CommitCount.Should().Be(1);

            var cExecFail = new StrictYieldingPgConnection();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                cExecFail.ExecuteInMultiPlaneReadOnlyTransactionAsync<int>(mpHolding, async (_, _, _) =>
                {
                    await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
                    throw new InvalidOperationException("Boom");
                }));
            cExecFail.StrictTransactions.Single().RollbackCount.Should().Be(1);

            var cStreamOk = new StrictYieldingPgConnection
            {
                ReaderResponder = _ => new YieldingMultiResultReader((["val"], [[7], [8]]))
            };
            var streamList = new List<int>();
            await foreach (var item in cStreamOk.StreamMultiPlaneReadOnlyAsync<int>(mpHolding, new CommandDefinition("SELECT val")))
            {
                streamList.Add(item);
            }

            streamList.Should().Equal(7, 8);
            cStreamOk.StrictTransactions.Single().CommitCount.Should().Be(1);

            var cStreamFail = new StrictYieldingPgConnection
            {
                ReaderResponder = _ => new YieldingMultiResultReader(1, (["val"], [[7], [8]]))
            };
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await foreach (var _ in cStreamFail.StreamMultiPlaneReadOnlyAsync<int>(mpHolding, new CommandDefinition("SELECT val")))
                {
                }
            });
            cStreamFail.StrictTransactions.Single().RollbackCount.Should().Be(1);
        });
    }

    [Fact]
    public async Task ExactSql_Parameters_Options_Cancellation_And_ExceptionMessages_KillRemainingMutants()
    {
        // 1. MultiPlaneReadOnlyPageResult boundary 0 vs -1 & exact message
        var zeroPage = new MultiPlaneReadOnlyPageResult<int>([], 0L);
        zeroPage.TotalCount.Should().Be(0L);
        ((Action)(() => _ = new MultiPlaneReadOnlyPageResult<int>([], -1L)))
            .Should().Throw<ArgumentOutOfRangeException>()
            .WithMessage("*Total count cannot be negative.*");

        // 2. PostgreSqlRlsCatalogAuditOptions & PostgreSqlRolePrivilegeOptions default sets
        var auditOpts = new PostgreSqlRlsCatalogAuditOptions();
        auditOpts.ExcludedSchemas.Should().BeEquivalentTo(["pg_catalog", "information_schema", "pg_toast", "migration"]);

        var roleOpts = new PostgreSqlRolePrivilegeOptions();
        roleOpts.ProhibitedUsernames.Should().BeEquivalentTo(["postgres", "root", "sa", "rds_superuser", "cloudsqlsuperuser", "azure_pg_admin"]);

        // 3. PostgreSqlRolePrivilegeVerifier: default timeout 10 when CommandTimeoutSeconds <= 0, no RequiredRole parameter when null, 4-col reader, Ensure throws exact message
        var cRoleNoMem = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((["rolsuper", "rolbypassrls", "current_user", "is_member"], [[false, false, "clean_app", false]]))
        };
        var rClean4 = await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(
            cRoleNoMem,
            new PostgreSqlRolePrivilegeOptions { RequiredRoleMembership = null, CommandTimeoutSeconds = 0 });
        rClean4.IsSuccess.Should().BeTrue();
        cRoleNoMem.Executed.Single().CommandTimeout.Should().Be(10);
        cRoleNoMem.Executed.Single().Parameters.Should().BeEmpty();
        cRoleNoMem.Executed.Single().CommandText.Should().NotContain("@RequiredRole");

        var cRole5Col = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((["rolsuper", "rolbypassrls", "current_user", "is_member", "session_user"], [[false, false, "clean_app", false, "root"]]))
        };
        (await Assert.ThrowsAsync<InvalidOperationException>(() => PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync(cRole5Col)))
            .Message.Should().Contain("PostgreSqlRole.ProhibitedUsername").And.Contain("root");

        // 4. PostgreSqlRlsDiagnostics messages
        var cDiagUnforced = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((["TableName", "HasRlsEnabled", "HasForceRlsEnabled"], [["invoices", true, false]]))
        };
        (await Assert.ThrowsAsync<InvalidOperationException>(() => PostgreSqlRlsDiagnostics.ValidateRlsPoliciesAsync(cDiagUnforced)))
            .Message.Should().Contain("FORCE ROW LEVEL SECURITY");

        var cDiagCatalogFail = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader(
                (["SchemaName", "TableName", "HasRlsEnabled", "HasForceRlsEnabled", "HasRestrictivePolicy"],
                 [["public", "bad_tbl", false, false, false]]))
        };
        var catFail = await PostgreSqlRlsDiagnostics.VerifyStrictRlsCatalogAsync(cDiagCatalogFail);
        catFail.IsFailure.Should().BeTrue();
        catFail.Error.Description.Should().Contain("RLS catalog verification failed on 1 table violation(s):").And.Contain("public.bad_tbl");

        // 5. Pre-canceled CancellationToken guards across all entrypoints
        using var canceledCts = new CancellationTokenSource();
        canceledCts.Cancel();
        var openConn = new StrictYieldingPgConnection();
        openConn.Open();
        using var openTx = openConn.BeginTransaction();
        var tCtx = new TenantContextBuilder().WithId(TidGuid).WithName("acme").BuildContext();
        var oCtx = new StubOrgCtx { Tenant = new TenantInfo(Tid, "acme"), CompanyId = CidGuid };
        var mpCtx = MultiPlaneExecutionContext.ForHoldingCompany(Tid, CidGuid);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.SetTenantRlsContextAsync(openTx, tCtx, cancellationToken: canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.SetCompanyRlsContextAsync(CidGuid, isLocal: true, transaction: openTx, cancellationToken: canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.SetDualTenantContextAsync(CidGuid, TidGuid, isLocal: true, transaction: openTx, cancellationToken: canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.SetRlsBypassContextAsync(false, cancellationToken: canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.ResetRlsSessionContextAsync(cancellationToken: canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.SetScopedSessionContextAsync("1", isLocal: false, cancellationToken: canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.ApplyMultiPlaneWriteRlsAsync(openTx, mpCtx, cancellationToken: canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.SetOrganizationRlsContextAsync(openTx, oCtx, cancellationToken: canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.SetOrganizationRlsContextBatchAsync(openTx, oCtx, cancellationToken: canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(openTx, mpCtx, cancellationToken: canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.VerifyLeastPrivilegeRuntimeRoleAsync(canceledCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in new PostgreSqlTenantStore(() => openConn).GetAllStreamAsync(canceledCts.Token))
            {
            }
        });

        // 6. Invalid GUC identifier exception messages across PostgreSqlRlsExtensions & MultiPlaneRlsWireContext
        (await Assert.ThrowsAsync<ArgumentException>(() => openConn.SetCompanyRlsContextAsync(CidGuid, isLocal: true, transaction: openTx, sessionVariable: "bad")))
            .Message.Should().Contain("Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: 'bad'.");
        (await Assert.ThrowsAsync<ArgumentException>(() => openConn.SetRlsBypassContextAsync(false, bypassSessionVariable: "bad")))
            .Message.Should().Contain("Received: 'bad'");
        (await Assert.ThrowsAsync<ArgumentException>(() => openConn.ResetRlsSessionContextAsync(companySessionVariable: "bad1")))
            .Message.Should().Contain("Received: 'bad1'");
        (await Assert.ThrowsAsync<ArgumentException>(() => openConn.ResetRlsSessionContextAsync(tenantSessionVariable: "bad2")))
            .Message.Should().Contain("Received: 'bad2'");
        (await Assert.ThrowsAsync<ArgumentException>(() => openConn.ResetRlsSessionContextAsync(bypassSessionVariable: "bad3")))
            .Message.Should().Contain("Received: 'bad3'");
        (await Assert.ThrowsAsync<ArgumentException>(() => openConn.SetScopedSessionContextAsync("1", isLocal: false, tenantSessionVariable: "bad4")))
            .Message.Should().Contain("Received: 'bad4'");
        (await Assert.ThrowsAsync<ArgumentException>(() => openConn.SetScopedSessionContextAsync("1", isLocal: false, userSessionVariable: "bad5")))
            .Message.Should().Contain("Received: 'bad5'");
        (await Assert.ThrowsAsync<ArgumentException>(() => openConn.SetScopedSessionContextAsync("1", isLocal: false, sessionIdVariable: "bad6")))
            .Message.Should().Contain("Received: 'bad6'");
        (await Assert.ThrowsAsync<ArgumentException>(() => openConn.ApplyMultiPlaneWriteRlsAsync(openTx, mpCtx, options: new PostgreSqlMultiPlaneRlsOptions { PlaneSessionVariable = "bad7" })))
            .Message.Should().Contain("Invalid PostgreSQL session variable name: 'bad7'");
        (await Assert.ThrowsAsync<TenantNotFoundException>(() => openConn.BeginDualTenantTransactionAsync(Guid.Empty, TidGuid)))
            .Message.Should().Contain("Tenant and Company identifiers must be non-empty");

        // 7. PostgreSqlOrganizationRlsExtensions: batch SQL, parameter values, variable validators, CompanyId=Guid.Empty, AllowedBranchIds empty vs non-empty, overflow error message
        (await Assert.ThrowsAsync<InvalidOperationException>(() => openConn.SetOrganizationRlsContextBatchAsync(null!, oCtx)))
            .Message.Should().Contain("PostgreSQL RLS context must be established inside an active transaction");
        (await Assert.ThrowsAsync<TenantNotFoundException>(() => openConn.SetOrganizationRlsContextBatchAsync(openTx, new StubOrgCtx { Tenant = new TenantInfo(Tid, "a"), IsResolved = false })))
            .Message.Should().Contain("Cannot establish PostgreSQL Organization RLS context");
        await Assert.ThrowsAsync<ArgumentException>(() => openConn.SetOrganizationRlsContextBatchAsync(openTx, oCtx, new OrganizationRlsOptions { TenantSessionVariable = "bad" }));
        await Assert.ThrowsAsync<ArgumentException>(() => openConn.SetOrganizationRlsContextBatchAsync(openTx, oCtx, new OrganizationRlsOptions { AllBranchesSessionVariable = "bad" }));
        await Assert.ThrowsAsync<ArgumentException>(() => openConn.SetOrganizationRlsContextBatchAsync(openTx, oCtx, new OrganizationRlsOptions { BranchIdsSessionVariable = "bad" }));
        await Assert.ThrowsAsync<ArgumentException>(() => openConn.SetOrganizationRlsContextBatchAsync(openTx, oCtx, new OrganizationRlsOptions { UsingBranchTempTableSessionVariable = "bad" }));

        (await Assert.ThrowsAsync<InvalidOperationException>(() => openConn.SetOrganizationRlsContextAsync(
            openTx,
            new StubOrgCtx { Tenant = new TenantInfo(Tid, "a"), AllowedBranchIds = [Bid1Guid, Bid2Guid], AllBranchesAllowed = false },
            new OrganizationRlsOptions { MaxAllowedBranchIds = 1, EnableTemporaryTableFallback = false })))
            .Message.Should().Contain("Serialized GUC variables risk byte limit overflow").And.Contain("EnableTemporaryTableFallback");

        openConn.Executed.Clear();
        await openConn.SetOrganizationRlsContextBatchAsync(
            openTx,
            new StubOrgCtx { Tenant = new TenantInfo(Tid, "a"), CompanyId = Guid.Empty, AllowedBranchIds = [], AllBranchesAllowed = false },
            new OrganizationRlsOptions { StatementTimeout = TimeSpan.Zero });
        var emptyOrgCmd = openConn.Executed.Single();
        emptyOrgCmd.CommandText.Should().EndWith(";");
        emptyOrgCmd.CommandText.Should().Contain(", set_config('app.using_branch_temp_table', @UsingTempTable, true);");
        emptyOrgCmd.Parameters["TenantId"].Should().Be(TidGuid.ToString());
        emptyOrgCmd.Parameters["CompanyId"].Should().Be(string.Empty);
        emptyOrgCmd.Parameters["AllBranches"].Should().Be("false");
        emptyOrgCmd.Parameters["BranchIds"].Should().Be(string.Empty);
        emptyOrgCmd.Parameters["UsingTempTable"].Should().Be("false");

        openConn.Executed.Clear();
        await openConn.SetOrganizationRlsContextBatchAsync(
            openTx,
            new StubOrgCtx { Tenant = new TenantInfo(Tid, "a"), CompanyId = CidGuid, AllowedBranchIds = [Bid1Guid, Bid2Guid], AllBranchesAllowed = false },
            new OrganizationRlsOptions { MaxAllowedBranchIds = 2, StatementTimeout = TimeSpan.Zero });
        var fullOrgCmd = openConn.Executed.Single();
        fullOrgCmd.Parameters["CompanyId"].Should().Be(CidGuid.ToString());
        fullOrgCmd.Parameters["BranchIds"].Should().Be($"{Bid1Guid},{Bid2Guid}");

        // 8. MultiPlaneRlsWireContext & UnifiedMultiPlaneRlsExtensions wire values, timeouts, and error messages
        await Assert.ThrowsAsync<ArgumentNullException>(() => UnifiedMultiPlaneRlsExtensions.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(null!, openTx, mpCtx));
        (await Assert.ThrowsAsync<InvalidOperationException>(() => openConn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(null!, mpCtx)))
            .Message.Should().Contain("Unified PostgreSQL RLS initialization requires an active DbTransaction");

        (await Assert.ThrowsAsync<InvalidOperationException>(() => openConn.ApplyMultiPlaneWriteRlsAsync(
            openTx,
            new RoguePlaneCtx { Plane = ExecutionPlane.Bootstrap, TenantId = Tid, IsBackgroundExecution = true })))
            .Message.Should().Contain("Bootstrap plane execution context must not carry");
        (await Assert.ThrowsAsync<InvalidOperationException>(() => openConn.ApplyMultiPlaneWriteRlsAsync(
            openTx,
            new RoguePlaneCtx { Plane = ExecutionPlane.Bootstrap, CompanyId = CidGuid, IsBackgroundExecution = true })))
            .Message.Should().Contain("Bootstrap plane execution context must not carry");

        (await Assert.ThrowsAsync<InvalidOperationException>(() => openConn.ApplyMultiPlaneWriteRlsAsync(
            openTx,
            new RoguePlaneCtx { Plane = ExecutionPlane.M2M, TenantId = Tid, ServicePrincipalId = SpGuid },
            options: new PostgreSqlMultiPlaneRlsOptions { RequireCompanyInM2MPlane = true })))
            .Message.Should().Be("Fail-closed RLS gate: M2M execution context requires non-empty TenantId, CompanyId, and ServicePrincipalId.");
        (await Assert.ThrowsAsync<InvalidOperationException>(() => openConn.ApplyMultiPlaneWriteRlsAsync(
            openTx,
            new RoguePlaneCtx { Plane = ExecutionPlane.M2M, TenantId = TenantId.Empty, ServicePrincipalId = SpGuid },
            options: new PostgreSqlMultiPlaneRlsOptions { RequireCompanyInM2MPlane = false })))
            .Message.Should().Be("Fail-closed RLS gate: M2M execution context requires non-empty TenantId and ServicePrincipalId.");

        (await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => openConn.ApplyMultiPlaneWriteRlsAsync(
            openTx,
            new RoguePlaneCtx { Plane = (ExecutionPlane)99 })))
            .Message.Should().Contain("Unsupported execution plane value.");

        // Control plane with UserId + BranchId on context -> Unified sets AllBranches="false", BranchId="", UserId=uid:D, ServicePrincipalId=""
        openConn.Executed.Clear();
        await openConn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(
            openTx,
            new RoguePlaneCtx { Plane = ExecutionPlane.Control, UserId = UidGuid, BranchId = Bid1Guid },
            new StubBranchContext { AllBranchesAllowed = true, BranchId = Bid1Guid },
            options: new PostgreSqlMultiPlaneRlsOptions { StatementTimeout = TimeSpan.FromTicks(5), LockTimeout = TimeSpan.FromTicks(5) });
        var ctrlUni = openConn.Executed.Single();
        ctrlUni.CommandText.Should().Contain("set_config('app.current_user_id', @UserId, true), set_config('app.current_service_principal_id', @ServicePrincipalId, true);");
        ctrlUni.CommandText.Should().Contain(" SET LOCAL statement_timeout = '1'; SET LOCAL lock_timeout = '1';");
        ctrlUni.Parameters["Plane"].Should().Be("CONTROL");
        ctrlUni.Parameters["TenantId"].Should().Be(string.Empty);
        ctrlUni.Parameters["CompanyId"].Should().Be(string.Empty);
        ctrlUni.Parameters["BranchId"].Should().Be(string.Empty);
        ctrlUni.Parameters["AllBranches"].Should().Be("false");
        ctrlUni.Parameters["BranchIds"].Should().Be(string.Empty);
        ctrlUni.Parameters["UserId"].Should().Be(UidGuid.ToString("D"));
        ctrlUni.Parameters["ServicePrincipalId"].Should().Be(string.Empty);

        // Bootstrap & Permissive Unspecified wire parameters
        openConn.Executed.Clear();
        await openConn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(openTx, MultiPlaneExecutionContext.ForBootstrap());
        var bootUni = openConn.Executed.Single();
        bootUni.Parameters["Plane"].Should().Be("BOOTSTRAP");
        bootUni.Parameters["TenantId"].Should().Be(string.Empty);
        bootUni.Parameters["CompanyId"].Should().Be(string.Empty);
        bootUni.Parameters["UserId"].Should().Be(string.Empty);
        bootUni.Parameters["ServicePrincipalId"].Should().Be(string.Empty);

        openConn.Executed.Clear();
        await openConn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(
            openTx,
            new RoguePlaneCtx { Plane = ExecutionPlane.Unspecified, UserId = UidGuid },
            options: new PostgreSqlMultiPlaneRlsOptions { FailClosedOnUnspecifiedPlane = false });
        var unspecUni = openConn.Executed.Single();
        unspecUni.Parameters["Plane"].Should().Be(string.Empty);
        unspecUni.Parameters["TenantId"].Should().Be(string.Empty);
        unspecUni.Parameters["CompanyId"].Should().Be(string.Empty);
        unspecUni.Parameters["UserId"].Should().Be(UidGuid.ToString("D"));
        unspecUni.Parameters["ServicePrincipalId"].Should().Be(string.Empty);

        // M2M with empty AllowedBranchIds [] and explicit CompanyId
        openConn.Executed.Clear();
        await openConn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(
            openTx,
            MultiPlaneExecutionContext.ForM2M(Tid, SpGuid, companyId: CidGuid),
            new StubBranchContext { AllowedBranchIds = [], AllBranchesAllowed = false });
        var m2mUni = openConn.Executed.Single();
        m2mUni.Parameters["TenantId"].Should().Be(TidGuid.ToString("D"));
        m2mUni.Parameters["CompanyId"].Should().Be(CidGuid.ToString("D"));
        m2mUni.Parameters["ServicePrincipalId"].Should().Be(SpGuid.ToString("D"));
        m2mUni.Parameters["BranchIds"].Should().Be(string.Empty);

        // 9. PostgreSqlReadOnlyRlsBatchExtensions: null guards, NpgsqlBatch validations, DynamicParameters & ServicePrincipal forwarding, compound SQL & timeouts
        using var npg = new NpgsqlConnection("Host=127.0.0.1;Database=test;Username=app;Password=pw");
        Assert.Throws<ArgumentNullException>(() => PostgreSqlReadOnlyRlsBatchExtensions.CreateMultiPlaneReadOnlyBatch(null!, mpCtx, "SELECT 1", IsolationLevel.ReadCommitted));
        Assert.Throws<ArgumentNullException>(() => PostgreSqlReadOnlyRlsBatchExtensions.CreateMultiPlaneReadOnlyBatch(null!, mpCtx, [new NpgsqlBatchCommand("SELECT 1")], IsolationLevel.ReadCommitted));
        Assert.Throws<ArgumentNullException>(() => npg.CreateMultiPlaneReadOnlyBatch(mpCtx, (IReadOnlyList<NpgsqlBatchCommand>)null!, IsolationLevel.ReadCommitted));
        Assert.Throws<ArgumentException>(() => npg.CreateMultiPlaneReadOnlyBatch(mpCtx, Array.Empty<NpgsqlBatchCommand>(), IsolationLevel.ReadCommitted))
            .Message.Should().Contain("At least one query batch command must be provided.");
        Assert.Throws<ArgumentException>(() => npg.CreateMultiPlaneReadOnlyBatch(mpCtx, [null!], IsolationLevel.ReadCommitted))
            .Message.Should().Contain("Query batch command entries cannot be null.");
        Assert.Throws<ArgumentException>(() => npg.CreateMultiPlaneReadOnlyBatch(mpCtx, [new NpgsqlBatchCommand("   ")], IsolationLevel.ReadCommitted))
            .Message.Should().Contain("Query batch command SQL text cannot be empty or whitespace.");

        await Assert.ThrowsAsync<ArgumentNullException>(() => PostgreSqlReadOnlyRlsBatchExtensions.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int>(null!, mpCtx, new CommandDefinition("SELECT 1")));
        await Assert.ThrowsAsync<ArgumentNullException>(() => PostgreSqlReadOnlyRlsBatchExtensions.QuerySingleMultiPlaneReadOnlyAsync<int>(null!, mpCtx, new CommandDefinition("SELECT 1")));
        await Assert.ThrowsAsync<ArgumentNullException>(() => PostgreSqlReadOnlyRlsBatchExtensions.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(null!, mpCtx, new CommandDefinition("SELECT 1")));
        await Assert.ThrowsAsync<ArgumentException>(() => openConn.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int>(mpCtx, new CommandDefinition("  ")))
            .ContinueWith(t => t.Result.Message.Should().Contain("Read-only SQL query text cannot be null, empty, or whitespace."));
        await Assert.ThrowsAsync<ArgumentException>(() => openConn.QuerySingleMultiPlaneReadOnlyAsync<int>(mpCtx, new CommandDefinition("  ")));
        await Assert.ThrowsAsync<ArgumentException>(() => openConn.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(mpCtx, new CommandDefinition("  ")));
        await Assert.ThrowsAsync<ArgumentException>(() => openConn.QueryPageMultiPlaneReadOnlyAsync<int>(mpCtx, "  ", "SELECT 1"));
        await Assert.ThrowsAsync<ArgumentException>(() => openConn.QueryPageMultiPlaneReadOnlyAsync<int>(mpCtx, "SELECT 1", "  "));

        // DynamicParameters + M2M ServicePrincipalId + Custom options + Sub-ms StatementTimeout & LockTimeout in compound read-only queries
        var customRoOpts = new PostgreSqlMultiPlaneRlsOptions
        {
            PlaneSessionVariable = "custom.plane",
            TenantSessionVariable = "custom.tid",
            CompanySessionVariable = "custom.cid",
            UserSessionVariable = "custom.uid",
            ServicePrincipalSessionVariable = "custom.spid",
            StatementTimeout = TimeSpan.FromTicks(5),
            LockTimeout = TimeSpan.FromTicks(5)
        };
        var userDp = new DynamicParameters();
        userDp.Add("FilterCode", "INV-99", DbType.String);
        var m2mCtx = MultiPlaneExecutionContext.ForM2M(Tid, SpGuid, companyId: CidGuid);

        var cCompound = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((["set_config"], [["M2M"]]), (["cnt"], [[1L]]), (["val"], [[100]]))
        };
        cCompound.Open();
        var paged = await cCompound.QueryPageMultiPlaneReadOnlyAsync<int>(
            m2mCtx,
            "SELECT COUNT(*) FROM inv WHERE code = @FilterCode;;",
            "SELECT 100 FROM inv WHERE code = @FilterCode;;",
            userDp,
            options: customRoOpts);
        paged.TotalCount.Should().Be(1L);
        var compoundExec = cCompound.Executed.Single();
        compoundExec.CommandText.Should().Contain(
            "SELECT set_config('custom.plane', @__el_rls_plane, true), " +
            "set_config('custom.tid', @__el_rls_tenant_id, true), " +
            "set_config('custom.cid', @__el_rls_company_id, true), " +
            "set_config('custom.uid', @__el_rls_user_id, true), " +
            "set_config('custom.spid', @__el_rls_sp_id, true); " +
            "SET LOCAL statement_timeout = '1'; SET LOCAL lock_timeout = '1';\n" +
            "SELECT COUNT(*) FROM inv WHERE code = @FilterCode\n;\n" +
            "SELECT 100 FROM inv WHERE code = @FilterCode\n;\nCOMMIT;");
        compoundExec.Parameters["FilterCode"].Should().Be("INV-99");
        compoundExec.Parameters["__el_rls_sp_id"].Should().Be(SpGuid.ToString("D"));

        // Also pass custom options to SingleOrDefault / Single / FirstOrDefault to kill options ?? DefaultOptions remove-left mutants
        cCompound.Executed.Clear();
        cCompound.ReaderResponder = _ => new YieldingMultiResultReader((["set_config"], [["M2M"]]), (["val"], [[55]]));
        (await cCompound.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int>(m2mCtx, new CommandDefinition("SELECT 55"), customRoOpts)).Should().Be(55);
        cCompound.Executed[^1].CommandText.Should().Contain("custom.plane");
        (await cCompound.QuerySingleMultiPlaneReadOnlyAsync<int>(m2mCtx, new CommandDefinition("SELECT 55"), customRoOpts)).Should().Be(55);
        cCompound.Executed[^1].CommandText.Should().Contain("custom.plane");
        (await cCompound.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(m2mCtx, new CommandDefinition("SELECT 55"), customRoOpts)).Should().Be(55);
        cCompound.Executed[^1].CommandText.Should().Contain("custom.plane");

        // 10. PostgreSqlTenantStore: Schema = "" omits schema dot, 63-byte table name succeeds, and exact error descriptions
        string[] storeCols = ["id", "name", "connection_string", "is_active", "properties"];
        var cNoSchema = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((storeCols, [[TidGuid, "acme", DBNull.Value, true, DBNull.Value]]))
        };
        cNoSchema.Open();
        var table63 = new string('t', 63);
        var storeNoSchema = new PostgreSqlTenantStore<TenantInfo>(
            () => cNoSchema,
            new PostgreSqlTenantStoreOptions { Schema = "   ", TableName = table63 });
        (await storeNoSchema.GetTenantAsync(Tid)).IsSuccess.Should().BeTrue();
        cNoSchema.Executed.Single().CommandText.Should().Contain($"FROM \"{table63}\"").And.NotContain($".\"{table63}\"");

        var nullFactoryRes = await new PostgreSqlTenantStore<TenantInfo>(() => null!).GetTenantAsync(Tid);
        nullFactoryRes.Error.Description.Should().Contain("The configured PostgreSQL connection factory returned null.");

        var cEmptyGuidRow = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((storeCols, [[Guid.Empty, "bad", DBNull.Value, true, DBNull.Value]]))
        };
        cEmptyGuidRow.Open();
        (await new PostgreSqlTenantStore<TenantInfo>(() => cEmptyGuidRow).GetTenantAsync(Tid))
            .Error.Description.Should().Contain("Database returned an empty tenant identifier (Guid.Empty).");

        var cNullPropRow = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((storeCols, [[TidGuid, "bad", DBNull.Value, true, "{\"Tier\":null}"]]))
        };
        cNullPropRow.Open();
        (await new PostgreSqlTenantStore<TenantInfo>(() => cNullPropRow).GetTenantAsync(Tid))
            .Error.Description.Should().Contain("Tenant properties JSON cannot contain a null value for key 'Tier'.");

        // 11. Round-2 sniper assertions: ResetOrganizationRlsContextAsync canceled, already-open OpenCount==1, ambient tx rejection, Math.Max timeouts (>1ms) & LockTimeout==Zero, custom Schema, Unified M2M branches, RoleVerifier superuser, SessionContext null guards
        using var cts2 = new CancellationTokenSource();
        cts2.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openConn.SetOrganizationRlsContextAsync(openTx, oCtx, cancellationToken: cts2.Token));

        await Assert.ThrowsAsync<ArgumentNullException>(() => new PostgreSqlTenantSessionContext().SetSessionContextAsync(null!, TidGuid, isLocal: true, transaction: openTx).AsTask());
        await Assert.ThrowsAsync<ArgumentNullException>(() => new PostgreSqlTenantSessionContext().ResetSessionContextAsync(null!).AsTask());
        await Assert.ThrowsAsync<ArgumentNullException>(() => PostgreSqlReadOnlyRlsBatchExtensions.ExecuteInMultiPlaneReadOnlyTransactionAsync<int>(null!, mpCtx, (_, _, _) => Task.FromResult(1)));
        await Assert.ThrowsAsync<ArgumentNullException>(() => PostgreSqlReadOnlyRlsBatchExtensions.ExecuteMultiPlaneReadOnlyBatchAsync(null!, mpCtx, "SELECT 1", (_, _) => Task.FromResult(1)));
        using var dummyNpg = new NpgsqlConnection("Host=127.0.0.1;Database=test;Username=app;Password=pw");
        await Assert.ThrowsAsync<ArgumentException>(() => dummyNpg.ExecuteMultiPlaneReadOnlyBatchAsync(mpCtx, "   ", (_, _) => Task.FromResult(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => dummyNpg.CreateMultiPlaneReadOnlyBatch(mpCtx, "SELECT 1", (IsolationLevel)999))
            .Message.Should().Contain("Unsupported PostgreSQL transaction isolation level.");

        // Ambient command transaction rejection across SingleOrDefault / Single / FirstOrDefault
        await Assert.ThrowsAsync<InvalidOperationException>(() => openConn.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int>(mpCtx, new CommandDefinition("SELECT 1", transaction: openTx)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => openConn.QuerySingleMultiPlaneReadOnlyAsync<int>(mpCtx, new CommandDefinition("SELECT 1", transaction: openTx)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => openConn.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(mpCtx, new CommandDefinition("SELECT 1", transaction: openTx)));

        // Already-open connection MUST NOT call OpenAsync again (OpenCount stays 1), plus QueryMultiPlaneReadOnlyAsync custom options & multi-second timeouts + LockTimeout=Zero
        var multiSecOpts = new PostgreSqlMultiPlaneRlsOptions
        {
            PlaneSessionVariable = "ro.plane",
            StatementTimeout = TimeSpan.FromSeconds(3),
            LockTimeout = TimeSpan.FromSeconds(4)
        };
        var zeroLockOpts = new PostgreSqlMultiPlaneRlsOptions
        {
            StatementTimeout = TimeSpan.FromSeconds(2),
            LockTimeout = TimeSpan.Zero
        };

        var cAlreadyOpen = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((["set_config"], [["M2M"]]), (["val"], [[77]]))
        };
        cAlreadyOpen.Open();
        cAlreadyOpen.OpenCount.Should().Be(1);
        (await cAlreadyOpen.QueryMultiPlaneReadOnlyAsync<int>(m2mCtx, new CommandDefinition("SELECT 77"), multiSecOpts)).Should().Equal(77);
        cAlreadyOpen.OpenCount.Should().Be(1);
        cAlreadyOpen.Executed[^1].CommandText.Should().Contain("ro.plane")
            .And.Contain("SET LOCAL statement_timeout = '3000';")
            .And.Contain("SET LOCAL lock_timeout = '4000';");

        (await cAlreadyOpen.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int>(m2mCtx, new CommandDefinition("SELECT 77"), zeroLockOpts)).Should().Be(77);
        cAlreadyOpen.OpenCount.Should().Be(1);
        cAlreadyOpen.Executed[^1].CommandText.Should().Contain("SET LOCAL statement_timeout = '2000';")
            .And.NotContain("lock_timeout");

        (await cAlreadyOpen.QuerySingleMultiPlaneReadOnlyAsync<int>(m2mCtx, new CommandDefinition("SELECT 77"))).Should().Be(77);
        cAlreadyOpen.OpenCount.Should().Be(1);
        (await cAlreadyOpen.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(m2mCtx, new CommandDefinition("SELECT 77"))).Should().Be(77);
        cAlreadyOpen.OpenCount.Should().Be(1);

        cAlreadyOpen.ReaderResponder = _ => new YieldingMultiResultReader((["set_config"], [["M2M"]]), (["cnt"], [[1L]]), (["val"], [[77]]));
        var pgAlready = await cAlreadyOpen.QueryPageMultiPlaneReadOnlyAsync<int>(m2mCtx, "SELECT 1", "SELECT 77");
        pgAlready.Items.Should().Equal(77);
        cAlreadyOpen.OpenCount.Should().Be(1);

        // UnifiedMultiPlaneRlsExtensions: multi-second timeouts, LockTimeout=Zero, M2M AllBranchesAllowed=true, M2M AllowedBranchIds=[Guid.Empty, Bid1Guid], M2M pinned BranchId fallback, and D-format wire GUIDs
        openConn.Executed.Clear();
        await openConn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(
            openTx,
            MultiPlaneExecutionContext.ForM2M(Tid, SpGuid, companyId: CidGuid, branchId: Bid1Guid),
            new StubBranchContext { AllowedBranchIds = [Guid.Empty, Bid1Guid], AllBranchesAllowed = false },
            options: multiSecOpts);
        var uniM2mAllow = openConn.Executed.Single();
        uniM2mAllow.CommandText.Should().Contain("SET LOCAL statement_timeout = '3000'; SET LOCAL lock_timeout = '4000';");
        uniM2mAllow.Parameters["TenantId"]!.ToString()!.Should().Contain("-");
        uniM2mAllow.Parameters["CompanyId"]!.ToString()!.Should().Contain("-");
        uniM2mAllow.Parameters["ServicePrincipalId"]!.ToString()!.Should().Contain("-");
        uniM2mAllow.Parameters["BranchIds"].Should().Be(Bid1Guid.ToString("D"));
        uniM2mAllow.Parameters["BranchId"].Should().Be(Bid1Guid.ToString("D"));
        uniM2mAllow.Parameters["AllBranches"].Should().Be("false");

        openConn.Executed.Clear();
        await openConn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(
            openTx,
            new RoguePlaneCtx { Plane = ExecutionPlane.Tenant, TenantId = Tid, CompanyId = CidGuid, BranchId = Bid2Guid, UserId = UidGuid },
            branchContext: null,
            options: zeroLockOpts);
        var uniPinned = openConn.Executed.Single();
        uniPinned.CommandText.Should().Contain("SET LOCAL statement_timeout = '2000';").And.NotContain("lock_timeout");
        uniPinned.Parameters["TenantId"].Should().Be(TidGuid.ToString("D"));
        uniPinned.Parameters["CompanyId"].Should().Be(CidGuid.ToString("D"));
        uniPinned.Parameters["UserId"].Should().Be(UidGuid.ToString("D"));
        uniPinned.Parameters["BranchIds"].Should().Be(Bid2Guid.ToString("D"));
        uniPinned.Parameters["BranchId"].Should().Be(Bid2Guid.ToString("D"));

        // Organization RLS: AllBranchesAllowed=true with non-empty AllowedBranchIds > MaxAllowedBranchIds MUST NOT fallback or emit branch list!
        openConn.Executed.Clear();
        await openConn.SetOrganizationRlsContextBatchAsync(
            openTx,
            new DisjointCompanyOrgCtx(new TenantInfo(Tid, "a"), hasCompany: false, companyId: CidGuid, allBranches: true, branches: [Bid1Guid, Bid2Guid]),
            new OrganizationRlsOptions { MaxAllowedBranchIds = 1, EnableTemporaryTableFallback = false, StatementTimeout = TimeSpan.Zero });
        var disjBatch = openConn.Executed.Single();
        disjBatch.Parameters["CompanyId"].Should().Be(string.Empty);
        disjBatch.Parameters["AllBranches"].Should().Be("true");
        disjBatch.Parameters["BranchIds"].Should().Be(string.Empty);

        openConn.Executed.Clear();
        await openConn.SetOrganizationRlsContextAsync(
            openTx,
            new DisjointCompanyOrgCtx(new TenantInfo(Tid, "a"), hasCompany: false, companyId: CidGuid, allBranches: false, branches: []),
            new OrganizationRlsOptions { StatementTimeout = TimeSpan.Zero });
        openConn.Executed.Should().Contain(cmd => cmd.CommandText.Contains("app.current_company_id") && cmd.Parameters.Values.Single()!.Equals(string.Empty));

        // PostgreSqlRlsDiagnostics exact remediation SQL in disabled table message & PostgreSqlRolePrivilegeVerifier superuser throw + PostgreSqlTenantStore explicit schema + slug param
        var cDiagDisabled = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((["TableName", "HasRlsEnabled", "HasForceRlsEnabled"], [["orders", false, false]]))
        };
        (await Assert.ThrowsAsync<InvalidOperationException>(() => PostgreSqlRlsDiagnostics.ValidateRlsPoliciesAsync(cDiagDisabled)))
            .Message.Should().Contain("Execute 'ALTER TABLE orders ENABLE ROW LEVEL SECURITY; ALTER TABLE orders FORCE ROW LEVEL SECURITY;' to enforce tenant isolation.");

        var cRoleSuper = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((["rolsuper", "rolbypassrls", "current_user", "is_member"], [[true, false, "app_worker", false]]))
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync(cRoleSuper));

        var cExplicitSchema = new StrictYieldingPgConnection
        {
            ReaderResponder = _ => new YieldingMultiResultReader((storeCols, [[TidGuid, "acme", DBNull.Value, true, DBNull.Value]]))
        };
        cExplicitSchema.Open();
        var storeExplicitSchema = new PostgreSqlTenantStore<TenantInfo>(
            () => cExplicitSchema,
            new PostgreSqlTenantStoreOptions { Schema = "tenant_cat", TableName = "tenants" });
        (await storeExplicitSchema.GetTenantByIdentifierAsync("acme")).IsSuccess.Should().BeTrue();
        cExplicitSchema.Executed.Single().CommandText.Should().Contain("FROM \"tenant_cat\".\"tenants\"");
        cExplicitSchema.Executed.Single().Parameters.Should().ContainSingle();
    }

    private sealed class DisjointCompanyOrgCtx(
        ITenantInfo tenant,
        bool hasCompany,
        Guid? companyId,
        bool allBranches,
        IReadOnlyList<Guid>? branches) : IOrganizationContext
    {
        public ITenantInfo? Tenant => tenant;
        public bool IsResolved => true;
        public TenantResolutionSource Source => TenantResolutionSource.Header;
        public Guid? OrganizationUnitId => companyId;
        public Guid? CompanyId => companyId;
        public bool HasCompanyContext => hasCompany;
        public Guid? BranchId => null;
        public IReadOnlyList<Guid> AllowedBranchIds => branches ?? [];
        public bool AllBranchesAllowed => allBranches;
    }
}
