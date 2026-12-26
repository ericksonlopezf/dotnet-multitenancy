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
using NpgsqlTypes;
using Xunit;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

public sealed class PostgreSqlReadOnlyRlsBatchExtensionsTests
{
    private static readonly Guid ValidTenantGuid = Guid.Parse("11111111-2222-7000-8000-000000000001");
    private static readonly TenantId ValidTenantId = new(ValidTenantGuid);
    private static readonly Guid ValidCompanyGuid = Guid.Parse("22222222-3333-7000-8000-000000000002");
    private static readonly Guid ValidUserGuid = Guid.Parse("33333333-4444-7000-8000-000000000003");

    private sealed record LedgerRow(Guid Id, string Code);

    private sealed class FakeOrgContext : IOrganizationContext
    {
        public ITenantInfo? Tenant { get; set; }
        public bool IsResolved => Tenant is not null && Tenant.Id.Value != Guid.Empty && Tenant.IsActive;
        public TenantResolutionSource Source => TenantResolutionSource.ExplicitScope;
        public Guid? CompanyId { get; set; }
        public Guid? BranchId { get; set; }
        public IReadOnlyList<Guid> AllowedBranchIds { get; set; } = [];
        public bool AllBranchesAllowed { get; set; }
    }

    private sealed class MultiResultSetFakeDbDataReader : DbDataReader
    {
        private readonly IReadOnlyList<(string[] Columns, object?[][] Rows)> _resultSets;
        private int _setIndex;
        private int _rowIndex = -1;
        private bool _closed;

        public MultiResultSetFakeDbDataReader(params (string[] Columns, object?[][] Rows)[] resultSets)
        {
            _resultSets = resultSets;
        }

        private (string[] Columns, object?[][] Rows) CurrentSet => _resultSets[_setIndex];

        public override int FieldCount => _setIndex < _resultSets.Count ? CurrentSet.Columns.Length : 0;
        public override bool HasRows => _setIndex < _resultSets.Count && CurrentSet.Rows.Length > 0;
        public override bool IsClosed => _closed;
        public override int RecordsAffected => -1;
        public override int Depth => 0;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));

        public override bool Read()
        {
            if (_closed || _setIndex >= _resultSets.Count)
            {
                return false;
            }

            _rowIndex++;
            return _rowIndex < CurrentSet.Rows.Length;
        }

        public override Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Read());
        }

        public override bool NextResult()
        {
            if (_closed)
            {
                return false;
            }

            _setIndex++;
            _rowIndex = -1;
            return _setIndex < _resultSets.Count;
        }

        public override Task<bool> NextResultAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(NextResult());
        }

        public override void Close() => _closed = true;
        public override bool IsDBNull(int ordinal) => CurrentSet.Rows[_rowIndex][ordinal] is null or DBNull;
        public override object GetValue(int ordinal) => CurrentSet.Rows[_rowIndex][ordinal] ?? DBNull.Value;

        public override int GetValues(object[] values)
        {
            int count = Math.Min(values.Length, FieldCount);
            for (int i = 0; i < count; i++)
            {
                values[i] = GetValue(i);
            }

            return count;
        }

        public override string GetName(int ordinal) => CurrentSet.Columns[ordinal];
        public override int GetOrdinal(string name) => Array.FindIndex(CurrentSet.Columns, c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
        public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;
        public override Type GetFieldType(int ordinal)
        {
            if (_rowIndex >= 0 && _rowIndex < CurrentSet.Rows.Length && CurrentSet.Rows[_rowIndex][ordinal] is { } v)
            {
                return v.GetType();
            }

            if (CurrentSet.Rows.Length > 0 && CurrentSet.Rows[0][ordinal] is { } firstVal)
            {
                return firstVal.GetType();
            }

            return typeof(string);
        }

        public override bool GetBoolean(int ordinal) => (bool)CurrentSet.Rows[_rowIndex][ordinal]!;
        public override byte GetByte(int ordinal) => (byte)CurrentSet.Rows[_rowIndex][ordinal]!;
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => 0;
        public override char GetChar(int ordinal) => (char)CurrentSet.Rows[_rowIndex][ordinal]!;
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => 0;
        public override Guid GetGuid(int ordinal) => (Guid)CurrentSet.Rows[_rowIndex][ordinal]!;
        public override short GetInt16(int ordinal) => (short)CurrentSet.Rows[_rowIndex][ordinal]!;
        public override int GetInt32(int ordinal) => Convert.ToInt32(CurrentSet.Rows[_rowIndex][ordinal], System.Globalization.CultureInfo.InvariantCulture);
        public override long GetInt64(int ordinal) => Convert.ToInt64(CurrentSet.Rows[_rowIndex][ordinal], System.Globalization.CultureInfo.InvariantCulture);
        public override float GetFloat(int ordinal) => (float)CurrentSet.Rows[_rowIndex][ordinal]!;
        public override double GetDouble(int ordinal) => (double)CurrentSet.Rows[_rowIndex][ordinal]!;
        public override string GetString(int ordinal) => (string)CurrentSet.Rows[_rowIndex][ordinal]!;
        public override decimal GetDecimal(int ordinal) => (decimal)CurrentSet.Rows[_rowIndex][ordinal]!;
        public override DateTime GetDateTime(int ordinal) => (DateTime)CurrentSet.Rows[_rowIndex][ordinal]!;
        public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);
    }

    [Fact]
    public void CreateMultiPlaneReadOnlyBatch_HoldingPlane_BuildsFourPipelinedCommandsWithCommitAndIsolatedParameters()
    {
        using var conn = new NpgsqlConnection("Host=127.0.0.1;Database=test;Username=app_user;Password=secret");
        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid, userId: ValidUserGuid)
            .Build();

        using var batch = conn.CreateMultiPlaneReadOnlyBatch(
            ctx,
            "SELECT id, code FROM accounting.accounts WHERE company_id = @CompanyId",
            parameters => parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = ValidCompanyGuid }));

        batch.BatchCommands.Count.Should().Be(4);
        batch.BatchCommands[0].CommandText.Should().Be("BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY;");

        var rlsCmd = batch.BatchCommands[1];
        rlsCmd.CommandText.Should().NotContain("false", "set_config(..., false) is strictly prohibited");
        rlsCmd.CommandText.Should().Contain("set_config('app.current_plane', $1, true)");
        rlsCmd.CommandText.Should().Contain("set_config('app.current_tenant_id', $2, true)");
        rlsCmd.CommandText.Should().Contain("set_config('app.current_company_id', $3, true)");
        rlsCmd.CommandText.Should().Contain("set_config('app.current_user_id', $4, true)");
        rlsCmd.CommandText.Should().Contain("set_config('app.current_service_principal_id', $5, true)");
        rlsCmd.CommandText.Should().Contain("set_config('statement_timeout', $6, true)");
        rlsCmd.CommandText.Should().Contain("set_config('lock_timeout', $7, true)");
        rlsCmd.Parameters.Count.Should().Be(7);
        rlsCmd.Parameters[0].Value.Should().Be("TENANT");
        rlsCmd.Parameters[1].Value.Should().Be(ValidTenantGuid.ToString("D"));
        rlsCmd.Parameters[2].Value.Should().Be(ValidCompanyGuid.ToString("D"));
        rlsCmd.Parameters[3].Value.Should().Be(ValidUserGuid.ToString("D"));
        rlsCmd.Parameters[4].Value.Should().Be(string.Empty);
        rlsCmd.Parameters[5].Value.Should().Be("30000");
        rlsCmd.Parameters[6].Value.Should().Be("10000");

        batch.BatchCommands[2].CommandText.Should().Be("SELECT id, code FROM accounting.accounts WHERE company_id = @CompanyId");
        batch.BatchCommands[2].Parameters.Count.Should().Be(1);
        batch.BatchCommands[2].Parameters["CompanyId"].Value.Should().Be(ValidCompanyGuid);

        batch.BatchCommands[3].CommandText.Should().Be("COMMIT;");
    }

    [Fact]
    public void CreateMultiPlaneReadOnlyBatch_ZeroTimeoutsAndGuardClauses_ValidatesStrictly()
    {
        using var conn = new NpgsqlConnection("Host=127.0.0.1;Database=test;Username=app_user;Password=secret");
        var opts = new PostgreSqlMultiPlaneRlsOptions
        {
            StatementTimeout = TimeSpan.Zero,
            LockTimeout = TimeSpan.Zero
        };

        using var batch = conn.CreateMultiPlaneReadOnlyBatch(
            context: null,
            querySql: "SELECT 1",
            options: opts);

        batch.BatchCommands[1].Parameters.Count.Should().Be(5);
        batch.BatchCommands[1].CommandText.Should().NotContain("statement_timeout");
        batch.BatchCommands[1].CommandText.Should().NotContain("lock_timeout");

        Action nullConn = () => PostgreSqlReadOnlyRlsBatchExtensions.CreateMultiPlaneReadOnlyBatch(null!, null, "SELECT 1");
        nullConn.Should().Throw<ArgumentNullException>();

        Action emptySql = () => conn.CreateMultiPlaneReadOnlyBatch(null, "   ");
        emptySql.Should().Throw<ArgumentException>();

        Action emptyList = () => conn.CreateMultiPlaneReadOnlyBatch(null, Array.Empty<NpgsqlBatchCommand>());
        emptyList.Should().Throw<ArgumentException>();

        Action blankCmd = () => conn.CreateMultiPlaneReadOnlyBatch(null, [new NpgsqlBatchCommand("  ")]);
        blankCmd.Should().Throw<ArgumentException>();

        Action nullEntry = () => conn.CreateMultiPlaneReadOnlyBatch(null, [new NpgsqlBatchCommand("SELECT 1"), null!]);
        nullEntry.Should().Throw<ArgumentException>();

        var lockOnlyOpts = new PostgreSqlMultiPlaneRlsOptions
        {
            StatementTimeout = TimeSpan.Zero,
            LockTimeout = TimeSpan.FromMilliseconds(0.5)
        };
        using var lockOnlyBatch = conn.CreateMultiPlaneReadOnlyBatch(null, "SELECT 1", options: lockOnlyOpts);
        lockOnlyBatch.BatchCommands[1].CommandText.Should().NotContain("statement_timeout");
        lockOnlyBatch.BatchCommands[1].CommandText.Should().Contain("set_config('lock_timeout', $6, true)");
        lockOnlyBatch.BatchCommands[1].Parameters.Count.Should().Be(6);
        lockOnlyBatch.BatchCommands[1].Parameters[5].Value.Should().Be("1");
    }

    [Theory]
    [InlineData(IsolationLevel.ReadCommitted, "BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY;")]
    [InlineData(IsolationLevel.Unspecified, "BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY;")]
    [InlineData(IsolationLevel.RepeatableRead, "BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;")]
    [InlineData(IsolationLevel.Snapshot, "BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;")]
    [InlineData(IsolationLevel.Serializable, "BEGIN ISOLATION LEVEL SERIALIZABLE READ ONLY;")]
    [InlineData(IsolationLevel.ReadUncommitted, "BEGIN ISOLATION LEVEL READ UNCOMMITTED READ ONLY;")]
    public void CreateMultiPlaneReadOnlyBatch_AllSupportedIsolationLevels_EmitsExpectedBeginCommand(
        IsolationLevel isolationLevel,
        string expectedSql)
    {
        using var conn = new NpgsqlConnection("Host=127.0.0.1;Database=test;Username=app_user;Password=secret");
        using var batch = conn.CreateMultiPlaneReadOnlyBatch(context: null, querySql: "SELECT 1", isolationLevel: isolationLevel);

        batch.BatchCommands[0].CommandText.Should().Be(expectedSql);
    }

    [Fact]
    public async Task QueryMultiPlaneReadOnlyAsync_SingleRoundtripWithLineComment_CommitsWithoutRollback()
    {
        var rowId = Guid.NewGuid();
        var conn = new FakeDbConnection
        {
            DataReaderFactory = _ => new MultiResultSetFakeDbDataReader(
                (["set_config"], [["TENANT"]]),
                (["Id", "Code"], [[rowId, "1001-CASH"]]))
        };

        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid, userId: ValidUserGuid)
            .Build();

        // Includes trailing SQL single-line comment without newline to prove COMMIT is never swallowed
        const string sql = """
            SELECT id AS Id, code AS Code
            FROM accounting.accounts
            WHERE company_id = @CompanyId -- active accounts only
            """;

        var rows = await conn.QueryMultiPlaneReadOnlyAsync<LedgerRow>(
            ctx,
            new CommandDefinition(sql, new { CompanyId = ValidCompanyGuid }));

        rows.Should().ContainSingle().Which.Should().Be(new LedgerRow(rowId, "1001-CASH"));
        conn.Commands.Should().HaveCount(1, "pipelined read-only query must execute in a single command roundtrip");
        conn.Transactions.Should().BeEmpty("compound pipelined command manages BEGIN READ ONLY ... COMMIT on wire without extra roundtrips");

        var executedSql = conn.Commands[0].CommandText;
        executedSql.Should().StartWith("BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY; SELECT set_config(");
        executedSql.Should().NotContain("false");
        executedSql.Should().EndWith("\n;\nCOMMIT;");
        executedSql.Should().NotContain("ROLLBACK");

        conn.Commands[0].Parameters["__el_rls_plane"].Value.Should().Be("TENANT");
        conn.Commands[0].Parameters["__el_rls_tenant_id"].Value.Should().Be(ValidTenantGuid.ToString("D"));
        conn.Commands[0].Parameters["__el_rls_company_id"].Value.Should().Be(ValidCompanyGuid.ToString("D"));
        conn.Commands[0].Parameters["__el_rls_user_id"].Value.Should().Be(ValidUserGuid.ToString("D"));
        conn.Commands[0].Parameters["CompanyId"].Value.Should().Be(ValidCompanyGuid);
    }

    [Fact]
    public async Task QuerySingleVariantsAndPageMultiPlaneReadOnlyAsync_ExecutesCountAndItemsInOneRoundtripWithZeroRollbacks()
    {
        var row1 = Guid.NewGuid();
        var row2 = Guid.NewGuid();
        var conn = new FakeDbConnection
        {
            DataReaderFactory = _ => new MultiResultSetFakeDbDataReader(
                (["set_config"], [["TENANT"]]),
                (["count"], [[42L]]),
                (["Id", "Code"], [[row1, "ACC-01"], [row2, "ACC-02"]]))
        };

        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid, userId: ValidUserGuid)
            .Build();

        var dynamicParams = new DynamicParameters();
        dynamicParams.Add("CompanyId", ValidCompanyGuid, DbType.Guid);
        dynamicParams.Add("Limit", 2, DbType.Int32);
        dynamicParams.Add("Offset", 0, DbType.Int32);

        var page = await conn.QueryPageMultiPlaneReadOnlyAsync<LedgerRow>(
            ctx,
            "SELECT COUNT(*) FROM accounting.accounts WHERE company_id = @CompanyId;",
            "SELECT id AS Id, code AS Code FROM accounting.accounts WHERE company_id = @CompanyId LIMIT @Limit OFFSET @Offset;",
            dynamicParams);

        page.TotalCount.Should().Be(42L);
        page.Items.Should().HaveCount(2);
        conn.Commands.Should().HaveCount(1, "count + items + RLS + BEGIN READ ONLY + COMMIT must run in 1 single roundtrip");
        conn.Commands[0].CommandText.Should().EndWith("\n;\nCOMMIT;");
        conn.Commands.Should().NotContain(c => c.CommandText.Contains("ROLLBACK", StringComparison.OrdinalIgnoreCase));

        // Verify Single, SingleOrDefault, FirstOrDefault, ExecuteScalar variants
        var singleConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new MultiResultSetFakeDbDataReader(
                (["set_config"], [["TENANT"]]),
                (["Value"], [[99]]))
        };

        var scalar = await singleConn.ExecuteScalarMultiPlaneReadOnlyAsync<int>(
            ctx,
            new CommandDefinition("SELECT 99 AS Value;;"));
        scalar.Should().Be(99);

        var singleVal = await singleConn.QuerySingleMultiPlaneReadOnlyAsync<int>(
            ctx,
            new CommandDefinition("SELECT 99 AS Value"));
        singleVal.Should().Be(99);

        var singleOrDefaultVal = await singleConn.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int?>(
            ctx,
            new CommandDefinition("SELECT 99 AS Value"));
        singleOrDefaultVal.Should().Be(99);

        singleConn.Commands.Should().HaveCount(3);
        singleConn.Commands.Should().NotContain(c => c.CommandText.Contains("ROLLBACK", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task QueryMultiPlaneReadOnlyAsync_WhenQueryThrows_ExecutesDefensiveRollbackOnlyOnError()
    {
        var conn = new FakeDbConnection
        {
            DataReaderFactory = _ => throw new InvalidOperationException("Simulated SQL execution timeout")
        };

        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid)
            .Build();

        await conn.Invoking(c => c.QueryMultiPlaneReadOnlyAsync<LedgerRow>(ctx, new CommandDefinition("SELECT * FROM broken")))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Simulated SQL execution timeout*");

        conn.Commands.Should().HaveCount(2);
        conn.Commands[1].CommandText.Should().Be("ROLLBACK;");
    }

    [Fact]
    public async Task ExecuteInMultiPlaneReadOnlyTransactionAsync_CommitsOnSuccessAndRollsBackStrictlyOnFailure()
    {
        var conn = new FakeDbConnection();
        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid)
            .Build();

        var result = await conn.ExecuteInMultiPlaneReadOnlyTransactionAsync(
            ctx,
            static (_, _, _) => Task.FromResult(777));

        result.Should().Be(777);
        var committedTx = conn.Transactions.Single();
        committedTx.IsCommitted.Should().BeTrue("read-only transactions MUST commit on success to avoid polluting xact_rollback");
        committedTx.IsRolledBack.Should().BeFalse();
        committedTx.IsDisposed.Should().BeTrue();

        var failConn = new FakeDbConnection();
        await failConn.Invoking(c => c.ExecuteInMultiPlaneReadOnlyTransactionAsync<int>(
                ctx,
                static (_, _, _) => throw new InvalidOperationException("Boom")))
            .Should().ThrowAsync<InvalidOperationException>();

        var rolledBackTx = failConn.Transactions.Single();
        rolledBackTx.IsCommitted.Should().BeFalse();
        rolledBackTx.IsRolledBack.Should().BeTrue();
        rolledBackTx.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public async Task StreamMultiPlaneReadOnlyAsync_FullConsumptionAndEarlyBreak_CommitsWithoutRollback()
    {
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var conn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                ["Id", "Code"],
                [[id1, "S1"], [id2, "S2"]])
        };
        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid)
            .Build();

        var fullList = new List<LedgerRow>();
        await foreach (var item in conn.StreamMultiPlaneReadOnlyAsync<LedgerRow>(ctx, new CommandDefinition("SELECT id AS Id, code AS Code FROM t")))
        {
            fullList.Add(item);
        }

        fullList.Should().HaveCount(2);
        conn.Transactions[0].IsCommitted.Should().BeTrue();
        conn.Transactions[0].IsRolledBack.Should().BeFalse();

        // Early break on first row MUST also commit cleanly without rollback
        await foreach (var _ in conn.StreamMultiPlaneReadOnlyAsync<LedgerRow>(ctx, new CommandDefinition("SELECT id AS Id, code AS Code FROM t")))
        {
            break;
        }

        conn.Transactions[1].IsCommitted.Should().BeTrue();
        conn.Transactions[1].IsRolledBack.Should().BeFalse();
    }

    [Fact]
    public async Task SetOrganizationRlsContextBatchAsync_CombinesFiveGucsIntoSingleRoundtrip()
    {
        var conn = new FakeDbConnection();
        conn.Open();
        var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);
        var branchId = Guid.NewGuid();
        var orgCtx = new FakeOrgContext
        {
            Tenant = new TenantInfo(ValidTenantId, "Acme"),
            CompanyId = ValidCompanyGuid,
            BranchId = branchId,
            AllowedBranchIds = [branchId],
            AllBranchesAllowed = false
        };

        await conn.SetOrganizationRlsContextBatchAsync(tx, orgCtx);

        conn.Commands.Should().ContainSingle("batched organization RLS setup must run in 1 roundtrip instead of 5");
        var cmd = conn.Commands[0];
        cmd.CommandText.Should().Contain("set_config('app.current_tenant_id', @TenantId, true)");
        cmd.CommandText.Should().Contain("set_config('app.current_company_id', @CompanyId, true)");
        cmd.CommandText.Should().Contain("set_config('app.all_branches_allowed', @AllBranches, true)");
        cmd.CommandText.Should().Contain("set_config('app.current_branch_ids', @BranchIds, true)");
        cmd.CommandText.Should().Contain("set_config('statement_timeout', @StatementTimeout, true)");
        cmd.CommandText.Should().NotContain("false");
    }

    [Fact]
    public void MultiPlaneReadOnlyPageResult_NegativeCountOrNullItems_ThrowsExpectedExceptions()
    {
        Action nullItems = () => _ = new MultiPlaneReadOnlyPageResult<int>(null!, 0);
        nullItems.Should().Throw<ArgumentNullException>();

        Action negCount = () => _ = new MultiPlaneReadOnlyPageResult<int>([], -1);
        negCount.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void MultiPlaneRlsWireContext_UnspecifiedPlaneWithNullUserId_SetsEmptyUserId()
    {
        var opts = new PostgreSqlMultiPlaneRlsOptions { FailClosedOnUnspecifiedPlane = false };

        var wire = MultiPlaneRlsWireContext.Resolve(context: null, options: opts);

        wire.Plane.Should().BeEmpty();
        wire.UserId.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadOnlyBatchAndStreamGuards_InvalidArgsAndClosedConnections_BehaveDeterministically()
    {
        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid)
            .Build();

        Action nullConnBatchWithIso = () =>
            ((NpgsqlConnection)null!).CreateMultiPlaneReadOnlyBatch(ctx, "SELECT 1", IsolationLevel.ReadCommitted);
        nullConnBatchWithIso.Should().Throw<ArgumentNullException>().WithParameterName("connection");

        using var closedConnForBatch = new NpgsqlConnection();
        var subMillisecondOpts = new PostgreSqlMultiPlaneRlsOptions
        {
            StatementTimeout = TimeSpan.FromMilliseconds(0.5),
            LockTimeout = TimeSpan.Zero
        };
        using (var batch = closedConnForBatch.CreateMultiPlaneReadOnlyBatch(ctx, "SELECT 1", options: subMillisecondOpts))
        {
            batch.BatchCommands.Count.Should().Be(4);
            batch.BatchCommands[1].CommandText.Should().Contain("statement_timeout");
            batch.BatchCommands[1].CommandText.Should().NotContain("lock_timeout");
            batch.BatchCommands[1].Parameters.Count.Should().Be(6);
            batch.BatchCommands[1].Parameters[5].Value.Should().Be("1");
        }

        await FluentActions.Awaiting(() =>
                ((NpgsqlConnection)null!).ExecuteMultiPlaneReadOnlyBatchAsync<int>(ctx, "SELECT 1", null!))
            .Should().ThrowAsync<ArgumentNullException>().WithParameterName("connection");

        await FluentActions.Awaiting(() =>
                closedConnForBatch.ExecuteMultiPlaneReadOnlyBatchAsync<int>(ctx, "   ", null!))
            .Should().ThrowAsync<ArgumentException>().WithParameterName("querySql");

        await FluentActions.Awaiting(() =>
                ((DbConnection)null!).ExecuteInMultiPlaneReadOnlyTransactionAsync<int>(ctx, null!))
            .Should().ThrowAsync<ArgumentNullException>().WithParameterName("connection");

        // Verify closed connections are explicitly opened by every Dapper read-only helper
        var rowId = Guid.NewGuid();
        var singleOrDefConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new MultiResultSetFakeDbDataReader((["set_config"], [["TENANT"]]), (["Value"], [[42]]))
        };
        singleOrDefConn.State.Should().Be(ConnectionState.Closed);
        (await singleOrDefConn.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int>(ctx, new CommandDefinition("SELECT 42"))).Should().Be(42);
        singleOrDefConn.State.Should().Be(ConnectionState.Open);

        var singleConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new MultiResultSetFakeDbDataReader((["set_config"], [["TENANT"]]), (["Value"], [[42]]))
        };
        (await singleConn.QuerySingleMultiPlaneReadOnlyAsync<int>(ctx, new CommandDefinition("SELECT 42"))).Should().Be(42);
        singleConn.State.Should().Be(ConnectionState.Open);

        var firstOrDefConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new MultiResultSetFakeDbDataReader((["set_config"], [["TENANT"]]), (["Value"], [[42]]))
        };
        (await firstOrDefConn.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(ctx, new CommandDefinition("SELECT 42"))).Should().Be(42);
        firstOrDefConn.State.Should().Be(ConnectionState.Open);

        var pageConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new MultiResultSetFakeDbDataReader(
                (["set_config"], [["TENANT"]]),
                (["count"], [[1L]]),
                (["Id", "Code"], [[rowId, "C1"]]))
        };
        (await pageConn.QueryPageMultiPlaneReadOnlyAsync<LedgerRow>(ctx, "SELECT 1", "SELECT id, code FROM t")).TotalCount.Should().Be(1L);
        pageConn.State.Should().Be(ConnectionState.Open);
    }

    [Fact]
    public async Task StreamMultiPlaneReadOnlyAsync_GuardsCancellationAndThreadFaultReset_BehaveCorrectly()
    {
        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid)
            .Build();

        await FluentActions.Awaiting(async () =>
        {
            await foreach (var _ in ((DbConnection)null!).StreamMultiPlaneReadOnlyAsync<int>(ctx, new CommandDefinition(" ")))
            {
            }
        }).Should().ThrowAsync<ArgumentNullException>().WithParameterName("connection");

        var guardConn = new FakeDbConnection();
        await FluentActions.Awaiting(async () =>
        {
            await foreach (var _ in guardConn.StreamMultiPlaneReadOnlyAsync<int>(ctx, new CommandDefinition("   ")))
            {
            }
        }).Should().ThrowAsync<ArgumentException>().WithParameterName("command");

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await FluentActions.Awaiting(async () =>
        {
            await foreach (var _ in guardConn.StreamMultiPlaneReadOnlyAsync<int>(
                               ctx,
                               new CommandDefinition("SELECT 1", cancellationToken: CancellationToken.None),
                               cancellationToken: cts.Token))
            {
            }
        }).Should().ThrowAsync<OperationCanceledException>();

        await FluentActions.Awaiting(async () =>
        {
            await foreach (var _ in guardConn.StreamMultiPlaneReadOnlyAsync<int>(
                               ctx,
                               new CommandDefinition("SELECT 1", cancellationToken: cts.Token),
                               cancellationToken: CancellationToken.None))
            {
            }
        }).Should().ThrowAsync<OperationCanceledException>();

        var queryThrowsConn = new FakeDbConnection
        {
            DataReaderFactory = _ => throw new InvalidOperationException("Query setup failed")
        };
        await FluentActions.Awaiting(async () =>
        {
            await foreach (var _ in queryThrowsConn.StreamMultiPlaneReadOnlyAsync<LedgerRow>(ctx, new CommandDefinition("SELECT 1")))
            {
            }
        }).Should().ThrowAsync<InvalidOperationException>();
        queryThrowsConn.Transactions.Single().IsRolledBack.Should().BeTrue();
        queryThrowsConn.Transactions.Single().IsCommitted.Should().BeFalse();

        // Consumer throws inside loop (rolls back), followed by early break on same thread (must commit, proving faultedThreads clears)
        var rowId = Guid.NewGuid();
        var streamConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                ["Id", "Code"],
                [[rowId, "S1"], [Guid.NewGuid(), "S2"]])
        };

        await FluentActions.Awaiting(async () =>
        {
            await foreach (var _ in streamConn.StreamMultiPlaneReadOnlyAsync<LedgerRow>(ctx, new CommandDefinition("SELECT id, code FROM t")))
            {
                throw new InvalidOperationException("Consumer aborted");
            }
        }).Should().ThrowAsync<InvalidOperationException>();

        streamConn.Transactions[0].IsRolledBack.Should().BeTrue();
        streamConn.Transactions[0].IsCommitted.Should().BeFalse();

        await foreach (var _ in streamConn.StreamMultiPlaneReadOnlyAsync<LedgerRow>(ctx, new CommandDefinition("SELECT id, code FROM t")))
        {
            break;
        }

        streamConn.Transactions[1].IsCommitted.Should().BeTrue("faultedThreads must be cleared when stream finishes/exits");
        streamConn.Transactions[1].IsRolledBack.Should().BeFalse();
    }
}
