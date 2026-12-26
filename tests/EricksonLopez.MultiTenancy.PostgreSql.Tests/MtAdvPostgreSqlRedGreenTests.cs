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

/// <summary>
/// Adversarial Red-Green security, Native AOT ADO.NET command fidelity, and branch-completeness tests
/// for PostgreSQL Row Level Security, multi-plane wire context, catalog/role diagnostics, read-only batching,
/// and <see cref="PostgreSqlTenantStore{TTenant}"/> (<c>MT-ADV-033</c>..<c>MT-ADV-035</c>, <c>MT-ADV-040</c>, <c>MT-ADV-041</c>, <c>E2E-01</c>).
/// </summary>
public sealed class MtAdvPostgreSqlRedGreenTests
{
    private static readonly Guid TenantAGuid = Guid.Parse("11111111-1111-7000-8000-000000000001");
    private static readonly TenantId TenantAId = new(TenantAGuid);
    private static readonly Guid TenantBGuid = Guid.Parse("11111111-1111-7000-8000-000000000002");
    private static readonly TenantId TenantBId = new(TenantBGuid);
    private static readonly Guid CompanyGuid = Guid.Parse("22222222-2222-7000-8000-000000000002");
    private static readonly Guid BranchAGuid = Guid.Parse("33333333-3333-7000-8000-000000000003");
    private static readonly Guid BranchBGuid = Guid.Parse("33333333-3333-7000-8000-000000000004");
    private static readonly Guid UserGuid = Guid.Parse("44444444-4444-7000-8000-000000000005");
    private static readonly Guid SpGuid = Guid.Parse("55555555-5555-7000-8000-000000000006");
    private static readonly string[] StoreColumns = ["id", "name", "connection_string", "is_active", "properties"];

    private sealed record LedgerItem(Guid Id, string Code);

    private sealed class StubOrgContext : IOrganizationContext
    {
        public ITenantInfo? Tenant { get; set; }
        public bool IsResolved => Tenant is not null && Tenant.Id.Value != Guid.Empty && Tenant.IsActive;
        public TenantResolutionSource Source => TenantResolutionSource.ExplicitScope;
        public Guid? CompanyId { get; set; }
        public Guid? BranchId { get; set; }
        public IReadOnlyList<Guid> AllowedBranchIds { get; set; } = [];
        public bool AllBranchesAllowed { get; set; }
    }

    private sealed class TrackingFakeDbConnection : FakeDbConnection
    {
        public bool ThrowOnOpen { get; set; }
        public bool ThrowOnRollbackCommand { get; set; }
        public bool FailNextCommit { get; set; }
        public int DisposeCallCount { get; private set; }

        public override Task OpenAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ThrowOnOpen)
            {
                throw new InvalidOperationException("Simulated PostgreSQL socket handshake failure.");
            }

            return base.OpenAsync(cancellationToken);
        }

        protected override DbCommand CreateDbCommand()
        {
            if (ThrowOnRollbackCommand)
            {
                var cmd = new FailingRollbackCommand { Connection = this };
                if (DataReaderFactory is not null)
                {
                    cmd.DataReaderFactory = DataReaderFactory;
                }

                Commands.Add(cmd);
                return cmd;
            }

            return base.CreateDbCommand();
        }

        protected override ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailNextCommit)
            {
                var tx = new FailingCommitTransaction(this, isolationLevel);
                Transactions.Add(tx);
                return new ValueTask<DbTransaction>(tx);
            }

            return base.BeginDbTransactionAsync(isolationLevel, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeCallCount++;
            }

            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            DisposeCallCount++;
            Close();
            return base.DisposeAsync();
        }
    }

    private sealed class FailingRollbackCommand : FakeDbCommand
    {
        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        {
            if (string.Equals(CommandText, "ROLLBACK;", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Simulated broken TCP pipe during ROLLBACK.");
            }

            return base.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private sealed class FailingCommitTransaction : FakeDbTransaction
    {
        public FailingCommitTransaction(DbConnection connection, IsolationLevel isolationLevel)
            : base(connection, isolationLevel)
        {
        }

        public override Task CommitAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated commit failure on read-only stream completion.");
    }

    private sealed class ThrowingMidStreamReader : DbDataReader
    {
        private int _reads;
        private bool _closed;

        public override int FieldCount => 2;
        public override bool HasRows => true;
        public override bool IsClosed => _closed;
        public override int RecordsAffected => -1;
        public override int Depth => 0;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));

        public override bool Read()
        {
            _reads++;
            if (_reads == 1)
            {
                return true;
            }

            throw new InvalidOperationException("Simulated wire corruption on row 2.");
        }

        public override Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Read());
        }

        public override bool NextResult() => false;
        public override void Close() => _closed = true;
        public override bool IsDBNull(int ordinal) => false;
        public override object GetValue(int ordinal) => ordinal == 0 ? TenantAGuid : "ROW-1";
        public override int GetValues(object[] values)
        {
            values[0] = TenantAGuid;
            values[1] = "ROW-1";
            return 2;
        }

        public override string GetName(int ordinal) => ordinal == 0 ? "Id" : "Code";
        public override int GetOrdinal(string name) => string.Equals(name, "Id", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        public override string GetDataTypeName(int ordinal) => ordinal == 0 ? nameof(Guid) : nameof(String);
        public override Type GetFieldType(int ordinal) => ordinal == 0 ? typeof(Guid) : typeof(string);
        public override bool GetBoolean(int ordinal) => false;
        public override byte GetByte(int ordinal) => 0;
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => 0;
        public override char GetChar(int ordinal) => 'A';
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => 0;
        public override Guid GetGuid(int ordinal) => TenantAGuid;
        public override short GetInt16(int ordinal) => 0;
        public override int GetInt32(int ordinal) => 0;
        public override long GetInt64(int ordinal) => 0;
        public override float GetFloat(int ordinal) => 0;
        public override double GetDouble(int ordinal) => 0;
        public override string GetString(int ordinal) => "ROW-1";
        public override decimal GetDecimal(int ordinal) => 0;
        public override DateTime GetDateTime(int ordinal) => DateTime.UnixEpoch;
        public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);
    }

    private sealed class MultiSetReader : DbDataReader
    {
        private readonly IReadOnlyList<(string[] Columns, object?[][] Rows)> _sets;
        private int _setIdx;
        private int _rowIdx = -1;
        private bool _closed;

        public MultiSetReader(params (string[] Columns, object?[][] Rows)[] sets) => _sets = sets;

        private (string[] Columns, object?[][] Rows) Current => _sets[_setIdx];
        public override int FieldCount => _setIdx < _sets.Count ? Current.Columns.Length : 0;
        public override bool HasRows => _setIdx < _sets.Count && Current.Rows.Length > 0;
        public override bool IsClosed => _closed;
        public override int RecordsAffected => -1;
        public override int Depth => 0;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));

        public override bool Read()
        {
            if (_closed || _setIdx >= _sets.Count)
            {
                return false;
            }

            _rowIdx++;
            return _rowIdx < Current.Rows.Length;
        }

        public override Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Read());
        }

        public override bool NextResult()
        {
            _setIdx++;
            _rowIdx = -1;
            return _setIdx < _sets.Count;
        }

        public override Task<bool> NextResultAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(NextResult());
        }

        public override void Close() => _closed = true;
        public override bool IsDBNull(int ordinal) => Current.Rows[_rowIdx][ordinal] is null or DBNull;
        public override object GetValue(int ordinal) => Current.Rows[_rowIdx][ordinal] ?? DBNull.Value;
        public override int GetValues(object[] values)
        {
            var count = Math.Min(values.Length, FieldCount);
            for (var i = 0; i < count; i++)
            {
                values[i] = GetValue(i);
            }

            return count;
        }

        public override string GetName(int ordinal) => Current.Columns[ordinal];
        public override int GetOrdinal(string name) => Array.FindIndex(Current.Columns, c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
        public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;
        public override Type GetFieldType(int ordinal) =>
            _rowIdx >= 0 && _rowIdx < Current.Rows.Length && Current.Rows[_rowIdx][ordinal] is { } v
                ? v.GetType()
                : (Current.Rows.Length > 0 && Current.Rows[0][ordinal] is { } f ? f.GetType() : typeof(string));
        public override bool GetBoolean(int ordinal) => (bool)Current.Rows[_rowIdx][ordinal]!;
        public override byte GetByte(int ordinal) => (byte)Current.Rows[_rowIdx][ordinal]!;
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => 0;
        public override char GetChar(int ordinal) => (char)Current.Rows[_rowIdx][ordinal]!;
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => 0;
        public override Guid GetGuid(int ordinal) => (Guid)Current.Rows[_rowIdx][ordinal]!;
        public override short GetInt16(int ordinal) => (short)Current.Rows[_rowIdx][ordinal]!;
        public override int GetInt32(int ordinal) => Convert.ToInt32(Current.Rows[_rowIdx][ordinal], System.Globalization.CultureInfo.InvariantCulture);
        public override long GetInt64(int ordinal) => Convert.ToInt64(Current.Rows[_rowIdx][ordinal], System.Globalization.CultureInfo.InvariantCulture);
        public override float GetFloat(int ordinal) => (float)Current.Rows[_rowIdx][ordinal]!;
        public override double GetDouble(int ordinal) => (double)Current.Rows[_rowIdx][ordinal]!;
        public override string GetString(int ordinal) => (string)Current.Rows[_rowIdx][ordinal]!;
        public override decimal GetDecimal(int ordinal) => (decimal)Current.Rows[_rowIdx][ordinal]!;
        public override DateTime GetDateTime(int ordinal) => (DateTime)Current.Rows[_rowIdx][ordinal]!;
        public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);
    }

    // MT-ADV-033: ADR-009 Transaction Enforcement, Fail-Closed Session Context,
    // Bypass RLS Transaction Scope, Scoped Session Context & Session Scrubbing

    [Fact]
    public async Task MtAdv033_TransactionEnforcement_RejectsIsLocalTrueOrBypassTrueWithoutTransaction()
    {
        var conn = new FakeDbConnection();

        await conn.Invoking(c => c.SetCompanyRlsContextAsync(CompanyGuid, isLocal: true, transaction: null))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*isLocal = true*DbTransaction*");

        await conn.Invoking(c => c.SetDualTenantContextAsync(CompanyGuid, TenantAGuid, isLocal: true, transaction: null))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*isLocal = true*DbTransaction*");

        await conn.Invoking(c => c.SetRlsBypassContextAsync(bypassRls: true, transaction: null))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*bypassRls = true*DbTransaction*");

        await conn.Invoking(c => c.SetScopedSessionContextAsync("tenant-42", isLocal: true, transaction: null))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*isLocal = true*DbTransaction*");

        await conn.Invoking(c => c.BeginDualTenantTransactionAsync(Guid.Empty, TenantAGuid))
            .Should().ThrowAsync<TenantNotFoundException>();

        await conn.Invoking(c => c.BeginDualTenantTransactionAsync(CompanyGuid, Guid.Empty))
            .Should().ThrowAsync<TenantNotFoundException>();

        conn.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task MtAdv033_PostgreSqlTenantSessionContext_FailsClosedWhenEitherTenantOrCompanyIsEmpty()
    {
        var conn = new FakeDbConnection();
        var strictCtx = new PostgreSqlTenantSessionContext(failClosed: true);

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            strictCtx.SetSessionContextAsync(null!, TenantAGuid, CompanyGuid).AsTask());
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            strictCtx.ResetSessionContextAsync(null!).AsTask());

        // Empty tenant with valid company MUST fail closed (|| check, not &&)
        await strictCtx.Invoking(s => s.SetSessionContextAsync(conn, Guid.Empty, CompanyGuid, isLocal: false).AsTask())
            .Should().ThrowAsync<TenantNotFoundException>();

        // Valid tenant with explicit Guid.Empty company MUST fail closed
        await strictCtx.Invoking(s => s.SetSessionContextAsync(conn, TenantAGuid, Guid.Empty, isLocal: false).AsTask())
            .Should().ThrowAsync<TenantNotFoundException>();

        // Default isLocal: true without transaction MUST fail closed per ADR-009
        await strictCtx.Invoking(s => s.SetSessionContextAsync(conn, TenantAGuid, CompanyGuid, isLocal: true, transaction: null).AsTask())
            .Should().ThrowAsync<InvalidOperationException>();

        var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);
        await strictCtx.SetSessionContextAsync(conn, TenantAGuid, companyId: null, isLocal: true, transaction: tx);
        conn.Commands.Last().Parameters["CompanyId"].Value.Should().Be(string.Empty);
        conn.Commands.Last().Parameters["TenantId"].Value.Should().Be(TenantAGuid.ToString());
        conn.Commands.Last().Transaction.Should().BeSameAs(tx);

        await strictCtx.ResetSessionContextAsync(conn, isLocal: true, transaction: tx);
        conn.Commands.Last().Parameters["CompanyId"].Value.Should().Be(string.Empty);
        conn.Commands.Last().Parameters["TenantId"].Value.Should().Be(string.Empty);

        var permissiveCtx = new PostgreSqlTenantSessionContext(failClosed: false);
        await permissiveCtx.SetSessionContextAsync(conn, Guid.Empty, Guid.Empty, isLocal: false);
        conn.Commands.Last().Parameters["TenantId"].Value.Should().Be(string.Empty);
    }

    [Fact]
    public async Task MtAdv033_SetRlsBypass_SetScopedSession_And_ResetRlsSession_CoverAllBranches()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlRlsExtensions.SetRlsBypassContextAsync(null!, false));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlRlsExtensions.ResetRlsSessionContextAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlRlsExtensions.SetScopedSessionContextAsync((DbConnection)null!, "t1"));

        var conn = new FakeDbConnection();

        // Closed connection ResetRlsSessionContextAsync is a safe no-op
        await conn.ResetRlsSessionContextAsync();
        conn.State.Should().Be(ConnectionState.Closed);
        conn.Commands.Should().BeEmpty();

        // Invalid GUC names on ResetRlsSessionContextAsync & SetRlsBypassContextAsync & SetScopedSessionContextAsync
        await conn.Invoking(c => c.SetRlsBypassContextAsync(false, bypassSessionVariable: "role"))
            .Should().ThrowAsync<ArgumentException>();
        await conn.Invoking(c => c.ResetRlsSessionContextAsync(companySessionVariable: "role"))
            .Should().ThrowAsync<ArgumentException>();
        await conn.Invoking(c => c.ResetRlsSessionContextAsync(tenantSessionVariable: "search_path"))
            .Should().ThrowAsync<ArgumentException>();
        await conn.Invoking(c => c.ResetRlsSessionContextAsync(bypassSessionVariable: "row_security"))
            .Should().ThrowAsync<ArgumentException>();

        var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);
        await conn.Invoking(c => c.SetScopedSessionContextAsync("1", transaction: tx, tenantSessionVariable: "role"))
            .Should().ThrowAsync<ArgumentException>();
        await conn.Invoking(c => c.SetScopedSessionContextAsync("1", transaction: tx, userSessionVariable: "role"))
            .Should().ThrowAsync<ArgumentException>();
        await conn.Invoking(c => c.SetScopedSessionContextAsync("1", transaction: tx, sessionIdVariable: "role"))
            .Should().ThrowAsync<ArgumentException>();

        // SetRlsBypassContextAsync: transaction-scoped true vs session-scoped false
        await conn.SetRlsBypassContextAsync(bypassRls: true, transaction: tx);
        conn.State.Should().Be(ConnectionState.Open);
        conn.Commands.Last().CommandText.Should().Be("SELECT set_config('app.bypass_rls', @BypassRls, true);");
        conn.Commands.Last().Parameters["BypassRls"].Value.Should().Be("true");

        await conn.SetRlsBypassContextAsync(bypassRls: false, transaction: null);
        conn.Commands.Last().CommandText.Should().Be("SELECT set_config('app.bypass_rls', @BypassRls, false);");
        conn.Commands.Last().Parameters["BypassRls"].Value.Should().Be("false");

        // SetScopedSessionContextAsync: closed -> open, non-null and null scalar values, isLocal true/false
        var scopedConn = new FakeDbConnection();
        var scopedTx = new FakeDbTransaction(scopedConn, IsolationLevel.ReadCommitted);
        await scopedConn.SetScopedSessionContextAsync("987654", "user-7", "sess-9", isLocal: true, transaction: scopedTx);
        scopedConn.State.Should().Be(ConnectionState.Open);
        scopedConn.Commands.Last().Parameters["TenantId"].Value.Should().Be("987654");
        scopedConn.Commands.Last().Parameters["UserId"].Value.Should().Be("user-7");
        scopedConn.Commands.Last().Parameters["SessionId"].Value.Should().Be("sess-9");

        await scopedConn.SetScopedSessionContextAsync(null, null, null, isLocal: false, transaction: null);
        scopedConn.Commands.Last().CommandText.Should().Contain(", false)");
        scopedConn.Commands.Last().Parameters["TenantId"].Value.Should().Be(string.Empty);

        // ResetRlsSessionContextAsync on open connection scrubs all 11 GUC variables
        await scopedConn.ResetRlsSessionContextAsync();
        var resetSql = scopedConn.Commands.Last().CommandText;
        resetSql.Should().Contain("app.current_company_id");
        resetSql.Should().Contain("app.current_tenant_id");
        resetSql.Should().Contain("app.bypass_rls");
        resetSql.Should().Contain("app.current_plane");
        resetSql.Should().Contain("app.current_user_id");
        resetSql.Should().Contain("app.current_session_id");
        resetSql.Should().Contain("app.current_service_principal_id");
        resetSql.Should().Contain("app.current_branch_id");
        resetSql.Should().Contain("app.current_branch_ids");
        resetSql.Should().Contain("app.all_branches_allowed");
        resetSql.Should().Contain("app.using_branch_temp_table");
    }

    // MT-ADV-034: Unqualified System GUC Blocking, Sub-Second StatementTimeout,
    // Organization Batch Fallback & Enterprise Transaction Edge Cases

    [Theory]
    [InlineData("role")]
    [InlineData("session_authorization")]
    [InlineData("row_security")]
    [InlineData("search_path")]
    [InlineData("statement_timeout")]
    [InlineData(".leading_dot")]
    [InlineData("trailing_dot.")]
    public async Task MtAdv034_SystemBuiltInUnqualifiedGucs_AreBlockedAcrossAllRlsEntrypoints(string unqualifiedGuc)
    {
        var conn = new FakeDbConnection();
        conn.Open();
        var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);
        var tenantCtx = new TenantContextBuilder().WithId(TenantAGuid).WithName("Acme").BuildContext();
        var orgCtx = new StubOrgContext { Tenant = new TenantInfo(TenantAId, "Acme"), CompanyId = CompanyGuid };
        var mpCtx = new MultiPlaneContextBuilder().AsHoldingCompanyPlane(TenantAId, CompanyGuid).Build();

        await conn.Invoking(c => c.SetTenantRlsContextAsync(tx, tenantCtx, sessionVariable: unqualifiedGuc))
            .Should().ThrowAsync<ArgumentException>();

        await conn.Invoking(c => c.SetCompanyRlsContextAsync(CompanyGuid, isLocal: true, transaction: tx, sessionVariable: unqualifiedGuc))
            .Should().ThrowAsync<ArgumentException>();

        await conn.Invoking(c => c.SetOrganizationRlsContextAsync(tx, orgCtx, new OrganizationRlsOptions { TenantSessionVariable = unqualifiedGuc }))
            .Should().ThrowAsync<ArgumentException>();

        await conn.Invoking(c => c.SetOrganizationRlsContextBatchAsync(tx, orgCtx, new OrganizationRlsOptions { CompanySessionVariable = unqualifiedGuc }))
            .Should().ThrowAsync<ArgumentException>();

        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, mpCtx, options: new PostgreSqlMultiPlaneRlsOptions { PlaneSessionVariable = unqualifiedGuc }))
            .Should().ThrowAsync<ArgumentException>();

        await conn.Invoking(c => c.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(tx, mpCtx, branchSessionVariable: unqualifiedGuc))
            .Should().ThrowAsync<ArgumentException>();

        await conn.Invoking(c => c.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(tx, mpCtx, allBranchesSessionVariable: unqualifiedGuc))
            .Should().ThrowAsync<ArgumentException>();

        await conn.Invoking(c => c.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(tx, mpCtx, branchIdsSessionVariable: unqualifiedGuc))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task MtAdv034_OrganizationRls_SubSecondTimeouts_BatchOverflow_And_EnterpriseTransactionBranches()
    {
        var conn = new FakeDbConnection();
        conn.Open();
        var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);
        var orgCtx = new StubOrgContext
        {
            Tenant = new TenantInfo(TenantAId, "Acme"),
            CompanyId = null,
            AllBranchesAllowed = true
        };

        // 250ms sub-second timeout MUST format as "250ms" (never "0s" infinite!)
        var subSecondOpts = new OrganizationRlsOptions { StatementTimeout = TimeSpan.FromMilliseconds(250) };
        await conn.SetOrganizationRlsContextAsync(tx, orgCtx, subSecondOpts);
        conn.Commands.Last().Parameters["StatementTimeout"].Value.Should().Be("250ms");

        // Sub-millisecond positive timeout clamps to "1ms"
        conn.Commands.Clear();
        await conn.SetOrganizationRlsContextBatchAsync(
            tx,
            orgCtx,
            new OrganizationRlsOptions { StatementTimeout = TimeSpan.FromTicks(5) });
        conn.Commands.Single().Parameters["StatementTimeout"].Value.Should().Be("1ms");
        conn.Commands.Single().Parameters["CompanyId"].Value.Should().Be(string.Empty);
        conn.Commands.Single().Parameters["AllBranches"].Value.Should().Be("true");
        conn.Commands.Single().Parameters["BranchIds"].Value.Should().Be(string.Empty);

        // Zero timeout omits statement_timeout in SetOrganizationRlsContextBatchAsync
        conn.Commands.Clear();
        await conn.SetOrganizationRlsContextBatchAsync(
            tx,
            orgCtx,
            new OrganizationRlsOptions { StatementTimeout = TimeSpan.Zero });
        conn.Commands.Single().CommandText.Should().NotContain("statement_timeout");

        // Batch guard clauses & overflow fallback to temp table
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlOrganizationRlsExtensions.SetOrganizationRlsContextBatchAsync(null!, tx, orgCtx));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            conn.SetOrganizationRlsContextBatchAsync(tx, null!));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            conn.SetOrganizationRlsContextBatchAsync(null!, orgCtx));
        await Assert.ThrowsAsync<TenantNotFoundException>(() =>
            conn.SetOrganizationRlsContextBatchAsync(tx, new StubOrgContext { Tenant = null }));

        var overflowCtx = new StubOrgContext
        {
            Tenant = new TenantInfo(TenantAId, "Acme"),
            AllBranchesAllowed = false,
            AllowedBranchIds = [BranchAGuid, BranchBGuid]
        };
        conn.Commands.Clear();
        await conn.SetOrganizationRlsContextBatchAsync(
            tx,
            overflowCtx,
            new OrganizationRlsOptions { MaxAllowedBranchIds = 1, EnableTemporaryTableFallback = true });
        conn.Commands.Should().Contain(c => c.CommandText == "DELETE FROM temp_allowed_branches;");

        // BeginEnterpriseTransactionAsync on already-open connection and throwing rollback connection
        var openTx = await conn.BeginEnterpriseTransactionAsync(orgCtx);
        openTx.Should().NotBeNull();

        var deadConn = new ThrowingRollbackDbConnection();
        await deadConn.Invoking(c => c.BeginEnterpriseTransactionAsync(new StubOrgContext { Tenant = null }))
            .Should().ThrowAsync<TenantNotFoundException>();
        deadConn.Transactions.Single().IsDisposed.Should().BeTrue();
    }

    // MT-ADV-035: PostgreSqlRlsDiagnostics & Role Privilege Verification

    [Fact]
    public async Task MtAdv035_DiagnosticsAndRoleVerifiers_CatchDisabledRls_SessionUser_And_TableOwnerBypass()
    {
        // 1. ValidateRlsPoliciesAsync MUST reject tables with RLS completely disabled (hasRls == false)
        var disabledRlsConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                ["TableName", "HasRlsEnabled", "HasForceRlsEnabled"],
                [["tenant_ledgers", false, false]])
        };

        await disabledRlsConn.Invoking(c => PostgreSqlRlsDiagnostics.ValidateRlsPoliciesAsync(c))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*tenant_ledgers*does not have Row Level Security enabled*");

        // 2. VerifyStrictRlsCatalogAsync skips pg_toast_temp* and pg_temp*
        var tempOnlyConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                ["SchemaName", "TableName", "HasRlsEnabled", "HasForceRlsEnabled", "HasRestrictivePolicy"],
                [
                    ["pg_temp_12", "scratch", false, false, false],
                    ["pg_toast_temp_12", "scratch_toast", false, false, false],
                    ["public", "invoices", true, true, true]
                ])
        };
        var catalogRes = await PostgreSqlRlsDiagnostics.VerifyStrictRlsCatalogAsync(tempOnlyConn);
        catalogRes.IsSuccess.Should().BeTrue();

        // 3. PostgreSqlRolePrivilegeVerifier catches prohibited session_user ('postgres' after SET ROLE app_user)
        var roleColumns6 = new[] { "rolsuper", "rolbypassrls", "current_user", "is_member", "session_user", "owns_unforced_tables" };
        var setRoleBypassConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(roleColumns6, [[false, false, "app_user", true, "postgres", false]])
        };
        var sessionRoleRes = await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(setRoleBypassConn);
        sessionRoleRes.IsFailure.Should().BeTrue();
        sessionRoleRes.Error.Code.Should().Be("PostgreSqlRole.ProhibitedUsername");
        sessionRoleRes.Error.Description.Should().Contain("postgres");

        // 4. PostgreSqlRolePrivilegeVerifier catches table ownership without FORCE RLS
        var ownerBypassConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(roleColumns6, [[false, false, "app_user", true, "app_user", true]])
        };
        var ownerRes = await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(ownerBypassConn);
        ownerRes.IsFailure.Should().BeTrue();
        ownerRes.Error.Code.Should().Be("PostgreSqlRole.TableOwnerBypassProhibited");

        // 5. UnifiedMultiPlaneRlsExtensions.VerifyLeastPrivilegeRuntimeRoleAsync covers all branches
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            UnifiedMultiPlaneRlsExtensions.VerifyLeastPrivilegeRuntimeRoleAsync(null!));

        var emptyRoleConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(["RoleName", "IsSuperuser", "HasBypassRls"], Array.Empty<object?[]>())
        };
        await emptyRoleConn.Invoking(c => c.VerifyLeastPrivilegeRuntimeRoleAsync())
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Unable to inspect runtime PostgreSQL role*");

        var superRoleConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(["RoleName", "IsSuperuser", "HasBypassRls"], [["app_user", true, false]])
        };
        superRoleConn.Open();
        await superRoleConn.Invoking(c => c.VerifyLeastPrivilegeRuntimeRoleAsync())
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*superuser=True*");

        var bypassRoleConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(["RoleName", "IsSuperuser", "HasBypassRls"], [["app_user", false, true]])
        };
        await bypassRoleConn.Invoking(c => c.VerifyLeastPrivilegeRuntimeRoleAsync())
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*bypassrls=True*");

        var cleanRoleConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(["RoleName", "IsSuperuser", "HasBypassRls"], [["app_user", false, false]])
        };
        await cleanRoleConn.VerifyLeastPrivilegeRuntimeRoleAsync();
        cleanRoleConn.State.Should().Be(ConnectionState.Open);
    }

    // MT-ADV-040: PostgreSqlTenantStore UUID Priority, Ambiguity, Disposal,
    // Corrupt JSON / Null Property Values, Identifier Bounds & GetAllStreamAsync

    [Fact]
    public async Task MtAdv040_PostgreSqlTenantStore_PreventsUuidSpoofHijack_AmbiguousNames_And_ConnectionLeaks()
    {
        // 1. Tenant B sets its name to Tenant A's UUID string; even if returned first, exact ID match wins!
        var spoofConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                StoreColumns,
                [
                    [TenantBGuid, TenantAGuid.ToString(), null, true, null],
                    [TenantAGuid, "real-tenant-a", null, true, null]
                ])
        };
        var spoofStore = new PostgreSqlTenantStore<TenantInfo>(() => spoofConn);
        var resolved = await spoofStore.GetTenantByIdentifierAsync(TenantAGuid.ToString());
        resolved.IsSuccess.Should().BeTrue();
        resolved.Value.Id.Should().Be(TenantAId);
        resolved.Value.Name.Should().Be("real-tenant-a");

        // 2. Duplicate case-insensitive tenant names ("Acme" vs "acme") fail closed
        var ambiguousConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                StoreColumns,
                [
                    [TenantAGuid, "Acme", null, true, null],
                    [TenantBGuid, "acme", null, true, null]
                ])
        };
        var ambiguousStore = new PostgreSqlTenantStore<TenantInfo>(() => ambiguousConn);
        var ambiguousRes = await ambiguousStore.GetTenantByIdentifierAsync("acme");
        ambiguousRes.IsFailure.Should().BeTrue();
        ambiguousRes.Error.Code.Should().Be("PostgreSqlStore.DatabaseError");
        ambiguousRes.Error.Description.Should().Contain("Ambiguous tenant identifier");

        // 3. Failed OpenAsync disposes newly created connection, while caller-owned open connection is NOT disposed
        var failingOpenConn = new TrackingFakeDbConnection { ThrowOnOpen = true };
        var failingOpenStore = new PostgreSqlTenantStore<TenantInfo>(() => failingOpenConn);
        var openFailRes = await failingOpenStore.GetTenantAsync(TenantAId);
        openFailRes.IsFailure.Should().BeTrue();
        failingOpenConn.DisposeCallCount.Should().BeGreaterThan(0);

        var callerOwnedOpenConn = new TrackingFakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                StoreColumns,
                [[TenantAGuid, "CallerOwned", null, true, "{\"Tier\":\"Pro\"}"]])
        };
        callerOwnedOpenConn.Open();
        var callerOwnedStore = new PostgreSqlTenantStore<TenantInfo>(() => callerOwnedOpenConn);
        var callerRes = await callerOwnedStore.GetTenantAsync(TenantAId);
        callerRes.IsSuccess.Should().BeTrue();
        callerOwnedOpenConn.State.Should().Be(ConnectionState.Open);
        callerOwnedOpenConn.DisposeCallCount.Should().Be(0);

        // Null connection factory return value fails closed
        var nullFactoryStore = new PostgreSqlTenantStore<TenantInfo>(() => null!);
        (await nullFactoryStore.GetTenantAsync(TenantAId)).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task MtAdv040_PostgreSqlTenantStore_RejectsEmptyGuid_NullJsonValues_OversizedIdentifiers_And_StreamsAllTenants()
    {
        // 1. Guid.Empty in DB row fails closed
        var emptyGuidConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                StoreColumns,
                [[Guid.Empty, "CorruptEmptyId", null, true, null]])
        };
        var emptyGuidStore = new PostgreSqlTenantStore<TenantInfo>(() => emptyGuidConn);
        (await emptyGuidStore.GetTenantAsync(TenantAId)).Error.Code.Should().Be("PostgreSqlStore.DatabaseError");

        // 2. JSON literal "null" maps cleanly to empty Properties, whereas {"Role": null} fails closed!
        var jsonNullLiteralConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                StoreColumns,
                [[TenantAGuid, "NullJsonLiteral", null, true, "null"]])
        };
        var jsonNullRes = await new PostgreSqlTenantStore<TenantInfo>(() => jsonNullLiteralConn).GetTenantAsync(TenantAId);
        jsonNullRes.IsSuccess.Should().BeTrue();
        jsonNullRes.Value.Properties.Should().BeEmpty();

        var nullPropValueConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                StoreColumns,
                [[TenantAGuid, "CorruptNullValue", null, true, "{\"RequiredPolicy\":null}"]])
        };
        var nullPropRes = await new PostgreSqlTenantStore<TenantInfo>(() => nullPropValueConn).GetTenantAsync(TenantAId);
        nullPropRes.IsFailure.Should().BeTrue();
        nullPropRes.Error.Code.Should().Be("PostgreSqlStore.DatabaseError");

        // 3. Identifier validation rejects NUL byte and >63 UTF-8 bytes
        var nulTableStore = new PostgreSqlTenantStore<TenantInfo>(
            () => new FakeDbConnection(),
            new PostgreSqlTenantStoreOptions { TableName = "tenants\0evil" });
        (await nulTableStore.GetTenantAsync(TenantAId)).Error.Description.Should().Contain("NUL");

        var longTableStore = new PostgreSqlTenantStore<TenantInfo>(
            () => new FakeDbConnection(),
            new PostgreSqlTenantStoreOptions { TableName = new string('a', 64) });
        (await longTableStore.GetTenantAsync(TenantAId)).Error.Description.Should().Contain("63-byte");

        // 4. GetAllStreamAsync (typed & untyped ITenantStore, default & CustomSelectAllQuery)
        var streamConn = new TrackingFakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                StoreColumns,
                [
                    [TenantAGuid, "TenantA", "Host=a", true, "{\"Region\":\"us\"}"],
                    [TenantBGuid, "TenantB", null, false, null]
                ])
        };
        var streamStore = new PostgreSqlTenantStore(() => streamConn);

        var streamed = new List<TenantInfo>();
        await foreach (var item in streamStore.GetAllStreamAsync())
        {
            streamed.Add(item);
        }

        streamed.Should().HaveCount(2);
        streamed[0].Id.Should().Be(TenantAId);
        streamed[1].Id.Should().Be(TenantBId);
        streamConn.Commands.Single().CommandText.Should().Be("SELECT \"id\", \"name\", \"connection_string\", \"is_active\", \"properties\" FROM \"public\".\"tenants\" ORDER BY \"id\";");
        streamConn.DisposeCallCount.Should().BeGreaterThan(0);

        // Untyped ITenantStore.GetAllStreamAsync with caller-owned open connection & CustomSelectAllQuery
        var openStreamConn = new TrackingFakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                StoreColumns,
                [[TenantAGuid, "OnlyActive", null, true, null]])
        };
        openStreamConn.Open();
        ITenantStore untypedStreamStore = new PostgreSqlTenantStore(
            () => openStreamConn,
            new PostgreSqlTenantStoreOptions { CustomSelectAllQuery = "SELECT id, name, connection_string, is_active, properties FROM active_tenants;" });

        var untypedItems = new List<ITenantInfo>();
        await foreach (var item in untypedStreamStore.GetAllStreamAsync())
        {
            untypedItems.Add(item);
        }

        untypedItems.Should().ContainSingle().Which.Id.Should().Be(TenantAId);
        openStreamConn.Commands.Single().CommandText.Should().Be("SELECT id, name, connection_string, is_active, properties FROM active_tenants;");
        openStreamConn.DisposeCallCount.Should().Be(0);
    }

    // MT-ADV-041 & E2E-01: Multi-Plane Anti-Contamination, Unified RLS Branch
    // Authorization, Read-Only Batch Isolation Levels & Stream Consumer Rollback

    [Fact]
    public async Task MtAdv041_MultiPlaneWireContext_And_UnifiedRls_EnforceAntiContaminationAndBranchAllowlist()
    {
        var conn = new FakeDbConnection();
        conn.Open();
        var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);

        // 1. FailClosedOnUnspecifiedPlane = true MUST reject Unspecified plane BEFORE inferring TENANT from TenantId
        var unspecifiedWithTenant = new TestMultiPlaneContext
        {
            Plane = ExecutionPlane.Unspecified,
            TenantId = TenantAId
        };
        var strictOpts = new PostgreSqlMultiPlaneRlsOptions { FailClosedOnUnspecifiedPlane = true };
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, unspecifiedWithTenant, options: strictOpts))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Unspecified*");

        // 2. Bootstrap requires IsBackgroundExecution == true and rejects UserId contamination
        var foregroundBootstrap = new TestMultiPlaneContext
        {
            Plane = ExecutionPlane.Bootstrap,
            IsBackgroundExecution = false
        };
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, foregroundBootstrap))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*IsBackgroundExecution*");

        var userContaminatedBootstrap = new TestMultiPlaneContext
        {
            Plane = ExecutionPlane.Bootstrap,
            IsBackgroundExecution = true,
            UserId = UserGuid
        };
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, userContaminatedBootstrap))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Bootstrap plane*");

        // 3. M2M rejects human UserId; Tenant rejects machine ServicePrincipalId
        var userContaminatedM2M = new TestMultiPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = TenantAId,
            ServicePrincipalId = SpGuid,
            UserId = UserGuid
        };
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, userContaminatedM2M))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*M2M*UserId*");

        var spContaminatedTenant = new TestMultiPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = TenantAId,
            ServicePrincipalId = SpGuid
        };
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, spContaminatedTenant))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Tenant plane*ServicePrincipalId*");

        // 4. Unified RLS: null branchContext defaults all_branches_allowed to "false" (fail-closed!)
        var holdingCtx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(TenantAId, CompanyGuid, branchId: BranchAGuid, userId: UserGuid)
            .Build();

        await conn.ApplyUnifiedMultiPlaneAndOrgReadOnlyRlsAsync(
            tx,
            holdingCtx,
            branchContext: null,
            options: new PostgreSqlMultiPlaneRlsOptions { StatementTimeout = TimeSpan.Zero, LockTimeout = TimeSpan.Zero });

        var readOnlyCmd = conn.Commands.Last();
        readOnlyCmd.CommandText.Should().StartWith("SET TRANSACTION READ ONLY; SELECT set_config(");
        readOnlyCmd.CommandText.Should().NotContain("statement_timeout");
        readOnlyCmd.CommandText.Should().NotContain("lock_timeout");
        readOnlyCmd.Parameters["AllBranches"].Value.Should().Be("false");
        readOnlyCmd.Parameters["BranchId"].Value.Should().Be(BranchAGuid.ToString("D"));
        readOnlyCmd.Parameters["BranchIds"].Value.Should().Be(BranchAGuid.ToString("D"));

        // 5. Unified RLS: unauthorized BranchId not in AllowedBranchIds throws InvalidOperationException
        var restrictedBranches = new StubBranchContext
        {
            BranchId = BranchAGuid,
            AllBranchesAllowed = false,
            AllowedBranchIds = [BranchBGuid]
        };
        await conn.Invoking(c => c.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(tx, holdingCtx, restrictedBranches))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not authorized in AllowedBranchIds*");

        // 6. Unified RLS: AllBranchesAllowed = true sets AllBranches="true" and BranchIds=""
        var unrestrictedBranches = new StubBranchContext
        {
            BranchId = null,
            AllBranchesAllowed = true,
            AllowedBranchIds = [BranchAGuid, BranchBGuid]
        };
        await conn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(
            tx,
            holdingCtx,
            unrestrictedBranches,
            explicitBranchId: BranchBGuid);
        conn.Commands.Last().Parameters["AllBranches"].Value.Should().Be("true");
        conn.Commands.Last().Parameters["BranchIds"].Value.Should().Be(string.Empty);
        conn.Commands.Last().Parameters["BranchId"].Value.Should().Be(BranchBGuid.ToString("D"));
    }

    [Fact]
    public async Task E2E01_ReadOnlyBatchAndStreaming_AmbientTxRejection_IsolationLevels_And_ConsumerExceptionRollback()
    {
        var holdingCtx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(TenantAId, CompanyGuid, userId: UserGuid)
            .Build();

        // 1. NpgsqlBatch isolation levels & guard clauses
        using var npgConn = new NpgsqlConnection("Host=127.0.0.1;Database=test;Username=app_user;Password=secret");
        using var serializableBatch = npgConn.CreateMultiPlaneReadOnlyBatch(
            holdingCtx,
            "SELECT 1",
            IsolationLevel.Serializable);
        serializableBatch.BatchCommands[0].CommandText.Should().Be("BEGIN ISOLATION LEVEL SERIALIZABLE READ ONLY;");

        using var readUncommittedBatch = npgConn.CreateMultiPlaneReadOnlyBatch(
            holdingCtx,
            "SELECT 1",
            IsolationLevel.ReadUncommitted);
        readUncommittedBatch.BatchCommands[0].CommandText.Should().Be("BEGIN ISOLATION LEVEL READ UNCOMMITTED READ ONLY;");

        npgConn.Invoking(c => c.CreateMultiPlaneReadOnlyBatch(holdingCtx, (string)null!))
            .Should().Throw<ArgumentNullException>();
        npgConn.Invoking(c => c.CreateMultiPlaneReadOnlyBatch(holdingCtx, [null!], IsolationLevel.ReadCommitted))
            .Should().Throw<ArgumentException>();
        npgConn.Invoking(c => c.CreateMultiPlaneReadOnlyBatch(holdingCtx, "SELECT 1", IsolationLevel.Chaos))
            .Should().Throw<ArgumentOutOfRangeException>();

        // 2. Reject non-null CommandDefinition.Transaction across all pipelined/streaming helpers
        var conn = new FakeDbConnection();
        conn.Open();
        var ambientTx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);
        var txCmd = new CommandDefinition("SELECT 1", transaction: ambientTx);

        await conn.Invoking(c => c.QueryMultiPlaneReadOnlyAsync<int>(holdingCtx, txCmd))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*cannot accept an existing DbTransaction*");
        await conn.Invoking(c => c.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int>(holdingCtx, txCmd))
            .Should().ThrowAsync<InvalidOperationException>();
        await conn.Invoking(c => c.QuerySingleMultiPlaneReadOnlyAsync<int>(holdingCtx, txCmd))
            .Should().ThrowAsync<InvalidOperationException>();
        await conn.Invoking(c => c.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(holdingCtx, txCmd))
            .Should().ThrowAsync<InvalidOperationException>();
        await conn.Invoking(async c =>
            {
                await foreach (var _ in c.StreamMultiPlaneReadOnlyAsync<int>(holdingCtx, txCmd))
                {
                }
            })
            .Should().ThrowAsync<InvalidOperationException>();

        // Null connection & blank SQL guards
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlReadOnlyRlsBatchExtensions.QueryMultiPlaneReadOnlyAsync<int>(null!, holdingCtx, new CommandDefinition("SELECT 1")));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlReadOnlyRlsBatchExtensions.QueryPageMultiPlaneReadOnlyAsync<int>(null!, holdingCtx, "SELECT 1", "SELECT 1"));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlReadOnlyRlsBatchExtensions.ExecuteInMultiPlaneReadOnlyTransactionAsync<int>(null!, holdingCtx, static (_, _, _) => Task.FromResult(1)));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            conn.ExecuteInMultiPlaneReadOnlyTransactionAsync<int>(holdingCtx, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlReadOnlyRlsBatchExtensions.ExecuteMultiPlaneReadOnlyBatchAsync<int>(null!, holdingCtx, "SELECT 1", static (_, _) => Task.FromResult(1)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            npgConn.ExecuteMultiPlaneReadOnlyBatchAsync<int>(holdingCtx, "   ", static (_, _) => Task.FromResult(1)));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            npgConn.ExecuteMultiPlaneReadOnlyBatchAsync<int>(holdingCtx, "SELECT 1", null!));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            conn.QueryMultiPlaneReadOnlyAsync<int>(holdingCtx, new CommandDefinition("   ")));

        // 3. QueryPageMultiPlaneReadOnlyAsync defaults to REPEATABLE READ snapshot isolation; QueryFirstOrDefault & error rollbacks
        var pageConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new MultiSetReader(
                (["set_config"], [["TENANT"]]),
                (["count"], [[1L]]),
                (["Id", "Code"], [[TenantAGuid, "INV-1"]]))
        };
        pageConn.Open();
        var zeroTimeoutOpts = new PostgreSqlMultiPlaneRlsOptions
        {
            StatementTimeout = TimeSpan.Zero,
            LockTimeout = TimeSpan.Zero
        };
        var page = await pageConn.QueryPageMultiPlaneReadOnlyAsync<LedgerItem>(
            holdingCtx,
            "SELECT COUNT(*) FROM invoices;",
            "SELECT id AS Id, code AS Code FROM invoices;",
            options: zeroTimeoutOpts);
        page.TotalCount.Should().Be(1L);
        pageConn.Commands.Single().CommandText.Should().StartWith("BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;");
        pageConn.Commands.Single().CommandText.Should().NotContain("statement_timeout");

        var firstConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new MultiSetReader(
                (["set_config"], [["TENANT"]]),
                (["Value"], [[123]]))
        };
        var firstVal = await firstConn.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(
            holdingCtx,
            new CommandDefinition("SELECT 123 AS Value"),
            IsolationLevel.RepeatableRead);
        firstVal.Should().Be(123);
        firstConn.Commands.Single().CommandText.Should().StartWith("BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;");

        // Failure paths across SingleOrDefault, Single, FirstOrDefault, Page + broken ROLLBACK closing connection
        var brokenRollbackConn = new TrackingFakeDbConnection
        {
            ThrowOnRollbackCommand = true,
            DataReaderFactory = _ => throw new InvalidOperationException("Query failed mid-batch")
        };
        brokenRollbackConn.Open();

        await brokenRollbackConn.Invoking(c => c.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<int>(holdingCtx, new CommandDefinition("SELECT 1")))
            .Should().ThrowAsync<InvalidOperationException>();
        brokenRollbackConn.State.Should().Be(ConnectionState.Closed, "when ROLLBACK fails on an aborted pipelined connection, connection must be closed");

        var errConn = new FakeDbConnection { DataReaderFactory = _ => throw new InvalidOperationException("Query failed") };
        await errConn.Invoking(c => c.QuerySingleMultiPlaneReadOnlyAsync<int>(holdingCtx, new CommandDefinition("SELECT 1")))
            .Should().ThrowAsync<InvalidOperationException>();
        await errConn.Invoking(c => c.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<int>(holdingCtx, new CommandDefinition("SELECT 1")))
            .Should().ThrowAsync<InvalidOperationException>();
        await errConn.Invoking(c => c.QueryPageMultiPlaneReadOnlyAsync<int>(holdingCtx, "SELECT 1", "SELECT 1"))
            .Should().ThrowAsync<InvalidOperationException>();

        // 4. StreamMultiPlaneReadOnlyAsync: consumer exception inside await foreach MUST trigger RollbackAsync (NOT CommitAsync!)
        var streamConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(
                ["Id", "Code"],
                [[TenantAGuid, "ROW-1"], [TenantBGuid, "ROW-2"]])
        };

        await streamConn.Invoking(async c =>
            {
                await foreach (var row in c.StreamMultiPlaneReadOnlyAsync<LedgerItem>(
                                   holdingCtx,
                                   new CommandDefinition("SELECT id AS Id, code AS Code FROM t")))
                {
                    if (row.Code == "ROW-1")
                    {
                        throw new InvalidOperationException("Downstream consumer crash while streaming");
                    }
                }
            })
            .Should().ThrowAsync<InvalidOperationException>();

        streamConn.Transactions[0].IsCommitted.Should().BeFalse("consumer exception must NOT commit read-only stream transaction");
        streamConn.Transactions[0].IsRolledBack.Should().BeTrue("consumer exception MUST roll back read-only stream transaction");

        // Consumer mid-stream cancellation triggers RollbackAsync
        using var streamCts = new CancellationTokenSource();
        await streamConn.Invoking(async c =>
            {
                await foreach (var _ in c.StreamMultiPlaneReadOnlyAsync<LedgerItem>(
                                   holdingCtx,
                                   new CommandDefinition("SELECT id AS Id, code AS Code FROM t"),
                                   cancellationToken: streamCts.Token))
                {
                    await streamCts.CancelAsync();
                    streamCts.Token.ThrowIfCancellationRequested();
                }
            })
            .Should().ThrowAsync<OperationCanceledException>();

        streamConn.Transactions[1].IsCommitted.Should().BeFalse();
        streamConn.Transactions[1].IsRolledBack.Should().BeTrue();

        // Initial QueryAsync failure & mid-stream MoveNext failure & CommitAsync failure on StreamMultiPlaneReadOnlyAsync
        var initialFailStreamConn = new FakeDbConnection
        {
            DataReaderFactory = _ => throw new InvalidOperationException("Initial stream query failed")
        };
        await initialFailStreamConn.Invoking(async c =>
            {
                await foreach (var _ in c.StreamMultiPlaneReadOnlyAsync<LedgerItem>(holdingCtx, new CommandDefinition("SELECT 1")))
                {
                }
            })
            .Should().ThrowAsync<InvalidOperationException>();
        initialFailStreamConn.Transactions.Single().IsRolledBack.Should().BeTrue();

        var midReadFailConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new ThrowingMidStreamReader()
        };
        await midReadFailConn.Invoking(async c =>
            {
                await foreach (var _ in c.StreamMultiPlaneReadOnlyAsync<LedgerItem>(holdingCtx, new CommandDefinition("SELECT 1")))
                {
                }
            })
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*wire corruption*");
        midReadFailConn.Transactions.Single().IsRolledBack.Should().BeTrue();

        var commitFailStreamConn = new TrackingFakeDbConnection
        {
            FailNextCommit = true,
            DataReaderFactory = _ => new FakeDbDataReader(["Id", "Code"], [[TenantAGuid, "R1"]])
        };
        await commitFailStreamConn.Invoking(async c =>
            {
                await foreach (var _ in c.StreamMultiPlaneReadOnlyAsync<LedgerItem>(holdingCtx, new CommandDefinition("SELECT 1")))
                {
                }
            })
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*commit failure*");
        commitFailStreamConn.Transactions.Single().IsRolledBack.Should().BeTrue();
    }
}
