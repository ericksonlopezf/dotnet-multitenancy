// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

public sealed class PostgreSqlMultiPlaneRlsAndRoleSecurityTests
{
    private static readonly Guid ValidTenantGuid = Guid.Parse("11111111-1111-7000-8000-000000000001");
    private static readonly TenantId ValidTenantId = new(ValidTenantGuid);
    private static readonly Guid ValidCompanyGuid = Guid.Parse("22222222-2222-7000-8000-000000000002");
    private static readonly Guid ValidUserGuid = Guid.Parse("33333333-3333-7000-8000-000000000003");
    private static readonly Guid ValidSpGuid = Guid.Parse("44444444-4444-7000-8000-000000000004");

    private static readonly string[] RoleColumns = ["rolsuper", "rolbypassrls", "current_user", "is_member"];
    private static readonly string[] CatalogColumns = ["SchemaName", "TableName", "HasRlsEnabled", "HasForceRlsEnabled", "HasRestrictivePolicy"];

    [Fact]
    public async Task ApplyMultiPlaneWriteRlsAsync_HoldingTenantPlane_SetsAllFiveTransactionalGucsAndTimeouts()
    {
        var conn = new FakeDbConnection();
        conn.Open();
        var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);
        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid, userId: ValidUserGuid)
            .Build();

        await conn.ApplyMultiPlaneWriteRlsAsync(tx, ctx);

        conn.Commands.Should().ContainSingle();
        var cmd = conn.Commands[0];
        cmd.Transaction.Should().BeSameAs(tx);
        cmd.CommandText.Should().NotContain("READ ONLY");
        cmd.CommandText.Should().NotContain("false", "session-scoped set_config(..., false) is strictly prohibited");
        cmd.CommandText.Should().Contain("set_config('app.current_plane', @Plane, true)");
        cmd.CommandText.Should().Contain("set_config('app.current_tenant_id', @TenantId, true)");
        cmd.CommandText.Should().Contain("set_config('app.current_company_id', @CompanyId, true)");
        cmd.CommandText.Should().Contain("set_config('app.current_user_id', @UserId, true)");
        cmd.CommandText.Should().Contain("set_config('app.current_service_principal_id', @ServicePrincipalId, true)");
        cmd.CommandText.Should().Contain("SET LOCAL statement_timeout = '30000';");
        cmd.CommandText.Should().Contain("SET LOCAL lock_timeout = '10000';");

        cmd.Parameters["Plane"].Value.Should().Be("TENANT");
        cmd.Parameters["TenantId"].Value.Should().Be(ValidTenantGuid.ToString("D"));
        cmd.Parameters["CompanyId"].Value.Should().Be(ValidCompanyGuid.ToString("D"));
        cmd.Parameters["UserId"].Value.Should().Be(ValidUserGuid.ToString("D"));
        cmd.Parameters["ServicePrincipalId"].Value.Should().Be(string.Empty);
    }

    [Fact]
    public async Task ApplyMultiPlaneReadOnlyRlsAsync_ControlPlaneWithZeroTimeouts_PrependsReadOnlyAndScrubsScope()
    {
        var conn = new FakeDbConnection();
        conn.Open();
        var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);
        var ctx = new MultiPlaneContextBuilder().AsControlPlane(ValidUserGuid).Build();
        var opts = new PostgreSqlMultiPlaneRlsOptions
        {
            StatementTimeout = TimeSpan.Zero,
            LockTimeout = TimeSpan.Zero
        };

        await conn.ApplyMultiPlaneReadOnlyRlsAsync(tx, ctx, opts);

        var cmd = conn.Commands.Single();
        cmd.CommandText.Should().StartWith("SET TRANSACTION READ ONLY; SELECT set_config(");
        cmd.CommandText.Should().NotContain("statement_timeout");
        cmd.CommandText.Should().NotContain("lock_timeout");
        cmd.Parameters["Plane"].Value.Should().Be("CONTROL");
        cmd.Parameters["TenantId"].Value.Should().Be(string.Empty);
        cmd.Parameters["CompanyId"].Value.Should().Be(string.Empty);
        cmd.Parameters["UserId"].Value.Should().Be(ValidUserGuid.ToString("D"));
        cmd.Parameters["ServicePrincipalId"].Value.Should().Be(string.Empty);
    }

    [Fact]
    public async Task ApplyMultiPlaneWriteRlsAsync_AllPlanesAndAdversarialPermutations_EnforcesFailClosedGates()
    {
        var conn = new FakeDbConnection();
        conn.Open();
        var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);

        var holdingOpts = new PostgreSqlMultiPlaneRlsOptions
        {
            RequireCompanyInM2MPlane = true,
            RequireCompanyInTenantPlane = true,
            RequireTenantInTenantPlane = true
        };

        // 1. Valid M2M Holding & Valid M2M Single-Tenant (CompanyId null)
        var m2mHolding = new MultiPlaneContextBuilder()
            .AsM2MPlane(ValidTenantId, ValidSpGuid, ValidCompanyGuid)
            .Build();
        await conn.ApplyMultiPlaneWriteRlsAsync(tx, m2mHolding, options: holdingOpts);
        conn.Commands.Last().Parameters["Plane"].Value.Should().Be("M2M");
        conn.Commands.Last().Parameters["CompanyId"].Value.Should().Be(ValidCompanyGuid.ToString("D"));
        conn.Commands.Last().Parameters["ServicePrincipalId"].Value.Should().Be(ValidSpGuid.ToString("D"));
        conn.Commands.Last().Parameters["UserId"].Value.Should().Be(string.Empty);

        var m2mSingle = new MultiPlaneContextBuilder().AsM2MPlane(ValidTenantId, ValidSpGuid).Build();
        await conn.ApplyMultiPlaneWriteRlsAsync(tx, m2mSingle);
        conn.Commands.Last().Parameters["CompanyId"].Value.Should().Be(string.Empty);

        // 2. Incomplete M2M permutations (missing CompanyId in holding, missing TenantId, missing ServicePrincipalId)
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, m2mSingle, options: holdingOpts))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*CompanyId*");
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, new TestMultiPlaneContext { Plane = ExecutionPlane.M2M, ServicePrincipalId = ValidSpGuid }))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*TenantId*");
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, new TestMultiPlaneContext { Plane = ExecutionPlane.M2M, TenantId = ValidTenantId }))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*ServicePrincipalId*");

        // 3. Valid Bootstrap vs Contaminated Bootstrap (TenantId, CompanyId, ServicePrincipalId)
        var bootstrapCtx = new MultiPlaneContextBuilder().AsBootstrapPlane().Build();
        await conn.ApplyMultiPlaneWriteRlsAsync(tx, bootstrapCtx);
        conn.Commands.Last().Parameters["Plane"].Value.Should().Be("BOOTSTRAP");

        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, new TestMultiPlaneContext { Plane = ExecutionPlane.Bootstrap, TenantId = ValidTenantId }))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Bootstrap plane*");
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, new TestMultiPlaneContext { Plane = ExecutionPlane.Bootstrap, CompanyId = ValidCompanyGuid }))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Bootstrap plane*");
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, new TestMultiPlaneContext { Plane = ExecutionPlane.Bootstrap, ServicePrincipalId = ValidSpGuid }))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Bootstrap plane*");

        // 4. Control plane: contaminated (Tenant, Company, SP) vs RejectContaminatedControlPlane = false vs null operator UserId
        var cleanControlNoUser = new TestMultiPlaneContext { Plane = ExecutionPlane.Control };
        await conn.ApplyMultiPlaneWriteRlsAsync(tx, cleanControlNoUser, explicitTenantId: Guid.Empty, explicitCompanyId: Guid.Empty);
        conn.Commands.Last().Parameters["UserId"].Value.Should().Be(string.Empty);

        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, cleanControlNoUser, explicitTenantId: ValidTenantGuid))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Control plane*");
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, cleanControlNoUser, explicitCompanyId: ValidCompanyGuid))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Control plane*");
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, new TestMultiPlaneContext { Plane = ExecutionPlane.Control, ServicePrincipalId = ValidSpGuid }))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Control plane*");

        var scrubControlOpts = new PostgreSqlMultiPlaneRlsOptions { RejectContaminatedControlPlane = false };
        await conn.ApplyMultiPlaneWriteRlsAsync(tx, cleanControlNoUser, explicitTenantId: ValidTenantGuid, options: scrubControlOpts);
        conn.Commands.Last().Parameters["Plane"].Value.Should().Be("CONTROL");
        conn.Commands.Last().Parameters["TenantId"].Value.Should().Be(string.Empty);

        // 5. Tenant plane: missing required Tenant/Company vs relaxed pre-tenant query
        var emptyTenantPlane = new TestMultiPlaneContext { Plane = ExecutionPlane.Tenant, UserId = Guid.Empty, ServicePrincipalId = Guid.Empty };
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, emptyTenantPlane, options: holdingOpts))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*TenantId*");
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, new TestMultiPlaneContext { Plane = ExecutionPlane.Tenant, TenantId = ValidTenantId }, options: holdingOpts))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*CompanyId*");

        var relaxedTenantOpts = new PostgreSqlMultiPlaneRlsOptions { RequireTenantInTenantPlane = false, RequireCompanyInTenantPlane = false };
        await conn.ApplyMultiPlaneWriteRlsAsync(tx, emptyTenantPlane, options: relaxedTenantOpts);
        conn.Commands.Last().Parameters["TenantId"].Value.Should().Be(string.Empty);
        conn.Commands.Last().Parameters["CompanyId"].Value.Should().Be(string.Empty);
        conn.Commands.Last().Parameters["UserId"].Value.Should().Be(string.Empty);

        // 6. Unspecified plane: null context, UserId-only context, FailClosedOnUnspecifiedPlane, inferred TENANT (Company only), inferred M2M (Tenant + SP), and out-of-range enum
        await conn.ApplyMultiPlaneWriteRlsAsync(tx, context: null);
        conn.Commands.Last().Parameters["Plane"].Value.Should().Be(string.Empty);

        await conn.ApplyMultiPlaneWriteRlsAsync(tx, new TestMultiPlaneContext { Plane = ExecutionPlane.Unspecified, UserId = ValidUserGuid });
        conn.Commands.Last().Parameters["UserId"].Value.Should().Be(ValidUserGuid.ToString("D"));

        var strictUnspecifiedOpts = new PostgreSqlMultiPlaneRlsOptions { FailClosedOnUnspecifiedPlane = true };
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, context: null, options: strictUnspecifiedOpts))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Unspecified*");

        await conn.ApplyMultiPlaneWriteRlsAsync(tx, context: null, explicitCompanyId: ValidCompanyGuid);
        conn.Commands.Last().Parameters["Plane"].Value.Should().Be("TENANT");

        var unspecifiedWithSp = new TestMultiPlaneContext
        {
            Plane = ExecutionPlane.Unspecified,
            TenantId = ValidTenantId,
            ServicePrincipalId = ValidSpGuid
        };
        await conn.ApplyMultiPlaneWriteRlsAsync(tx, unspecifiedWithSp);
        conn.Commands.Last().Parameters["Plane"].Value.Should().Be("M2M");

        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, new TestMultiPlaneContext { Plane = (ExecutionPlane)99 }))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task ApplyMultiPlaneWriteRlsAsync_NullGuardsAndInvalidGucIdentifiers_ThrowsArgumentExceptions()
    {
        var conn = new FakeDbConnection();
        var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);

        Func<Task> actNullConn = () => PostgreSqlMultiPlaneRlsExtensions.ApplyMultiPlaneWriteRlsAsync((FakeDbConnection)null!, tx, null);
        await actNullConn.Should().ThrowAsync<ArgumentNullException>().WithParameterName("connection");

        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(null!, null))
            .Should().ThrowAsync<ArgumentNullException>().WithParameterName("transaction");

        string badVar = "app.plane'; DROP TABLE users;--";
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, null, options: new PostgreSqlMultiPlaneRlsOptions { PlaneSessionVariable = "   " }))
            .Should().ThrowAsync<ArgumentException>();
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, null, options: new PostgreSqlMultiPlaneRlsOptions { PlaneSessionVariable = badVar }))
            .Should().ThrowAsync<ArgumentException>();
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, null, options: new PostgreSqlMultiPlaneRlsOptions { TenantSessionVariable = badVar }))
            .Should().ThrowAsync<ArgumentException>();
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, null, options: new PostgreSqlMultiPlaneRlsOptions { CompanySessionVariable = badVar }))
            .Should().ThrowAsync<ArgumentException>();
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, null, options: new PostgreSqlMultiPlaneRlsOptions { UserSessionVariable = badVar }))
            .Should().ThrowAsync<ArgumentException>();
        await conn.Invoking(c => c.ApplyMultiPlaneWriteRlsAsync(tx, null, options: new PostgreSqlMultiPlaneRlsOptions { ServicePrincipalSessionVariable = badVar }))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task BeginMultiPlaneTransactions_ClosedOpenAndFailingRollbackConnections_EnforceAtomicCleanup()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlMultiPlaneRlsExtensions.BeginMultiPlaneWriteTransactionAsync((FakeDbConnection)null!, null));

        var conn = new FakeDbConnection();
        var ctx = new MultiPlaneContextBuilder().AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid).Build();

        // First call opens closed connection; second call reuses already-open connection
        var writeTx = await conn.BeginMultiPlaneWriteTransactionAsync(ctx);
        conn.State.Should().Be(ConnectionState.Open);
        writeTx.Should().NotBeNull();

        var readTx = await conn.BeginMultiPlaneReadOnlyTransactionAsync(ctx);
        readTx.Should().NotBeNull();
        conn.Commands.Last().CommandText.Should().StartWith("SET TRANSACTION READ ONLY;");

        // Failure with working RollbackAsync
        var failConn = new FakeDbConnection();
        var badCtx = new TestMultiPlaneContext { Plane = ExecutionPlane.M2M, TenantId = ValidTenantId };
        await failConn.Invoking(c => c.BeginMultiPlaneWriteTransactionAsync(badCtx))
            .Should().ThrowAsync<InvalidOperationException>();

        var rolledBackTx = failConn.Transactions.Single();
        rolledBackTx.IsRolledBack.Should().BeTrue();
        rolledBackTx.IsDisposed.Should().BeTrue();

        // Failure when RollbackAsync also throws (socket died): disposes transaction and preserves original RLS exception
        var deadRollbackConn = new ThrowingRollbackDbConnection();
        await deadRollbackConn.Invoking(c => c.BeginMultiPlaneWriteTransactionAsync(badCtx))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*ServicePrincipalId*");

        deadRollbackConn.Transactions.Single().IsDisposed.Should().BeTrue();
    }

    [Theory]
    [InlineData(null, "PostgreSqlRole.EmptyConnectionString")]
    [InlineData("   ", "PostgreSqlRole.EmptyConnectionString")]
    [InlineData("NotAConnectionString===", "PostgreSqlRole.MalformedConnectionString")]
    [InlineData("Port=not_an_integer;Host=localhost", "PostgreSqlRole.MalformedConnectionString")]
    [InlineData("Host=localhost;Database=saas;", "PostgreSqlRole.MissingUsername")]
    [InlineData("Host=localhost;Database=saas;Username=postgres;Password=x", "PostgreSqlRole.ProhibitedUsername")]
    [InlineData("Host=localhost;Database=saas;Username=RDS_SUPERUSER;Password=x", "PostgreSqlRole.ProhibitedUsername")]
    public void VerifyConnectionString_AdversarialInputs_FailsClosed(string? connStr, string expectedCode)
    {
        var result = PostgreSqlRolePrivilegeVerifier.VerifyConnectionString(connStr);
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(expectedCode);
    }

    [Fact]
    public void VerifyConnectionString_CustomNullAndValidRoleOptions_EvaluatesAccurately()
    {
        var customOpts = new PostgreSqlRolePrivilegeOptions
        {
            ProhibitedUsernames = ["postgres", "acmetenant"]
        };

        var ownerResult = PostgreSqlRolePrivilegeVerifier.VerifyConnectionString(
            "Host=127.0.0.1;Database=acmetenant;Username=AcmeTenant;Password=secret",
            customOpts);
        ownerResult.IsFailure.Should().BeTrue();
        ownerResult.Error.Code.Should().Be("PostgreSqlRole.ProhibitedUsername");

        var nullListOpts = new PostgreSqlRolePrivilegeOptions
        {
            ProhibitedUsernames = null!
        };
        var nullListResult = PostgreSqlRolePrivilegeVerifier.VerifyConnectionString(
            "Host=127.0.0.1;Database=acmetenant;Username=app_user;Password=secret",
            nullListOpts);
        nullListResult.IsSuccess.Should().BeTrue();
        nullListResult.Value.Should().Be("app_user");

        var reportStruct = new PostgreSqlRolePrivilegeReport(
            CurrentRole: "postgres",
            IsSuperuser: true,
            CanBypassRls: true,
            IsMemberOfRequiredRole: false,
            IsCompliant: false,
            ViolationReason: "Superuser prohibited");
        reportStruct.ViolationReason.Should().Be("Superuser prohibited");
    }

    [Fact]
    public async Task VerifyRuntimeRoleAsync_AllPrivilegeAndConnectionVectors_EnforcesLeastPrivilege()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(null!));

        // 1. Empty pg_roles result on closed connection
        var emptyConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(RoleColumns, Array.Empty<object?[]>())
        };
        var emptyRes = await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(emptyConn);
        emptyRes.IsFailure.Should().BeTrue();
        emptyRes.Error.Code.Should().Be("PostgreSqlRole.InspectionFailed");

        // 2. Prohibited current_user ('postgres')
        var pgUserConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(RoleColumns, [[false, false, "postgres", true]])
        };
        (await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(pgUserConn))
            .Error.Code.Should().Be("PostgreSqlRole.ProhibitedUsername");

        // 3. rolsuper = true
        var superConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(RoleColumns, [[true, false, "custom_admin", true]])
        };
        (await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(superConn))
            .Error.Code.Should().Be("PostgreSqlRole.SuperuserProhibited");

        // 4. rolbypassrls = true
        var bypassConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(RoleColumns, [[false, true, "app_user", true]])
        };
        Func<Task> actBypass = () => PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync(bypassConn);
        await actBypass.Should().ThrowAsync<InvalidOperationException>().WithMessage("*NOBYPASSRLS*");

        // 5. RequiredRoleMembership missing
        var nonMemberConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(RoleColumns, [[false, false, "readonly_user", false]])
        };
        var bootstrapOpts = new PostgreSqlRolePrivilegeOptions { RequiredRoleMembership = "bootstrap_migrator" };
        (await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(nonMemberConn, bootstrapOpts))
            .Error.Code.Should().Be("PostgreSqlRole.MissingRequiredRoleMembership");

        // 6. Compliant app_user on already-open connection with CommandTimeoutSeconds <= 0 fallback
        var compliantConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(RoleColumns, [[false, false, "app_user", true]])
        };
        compliantConn.Open();
        var defaultCompliantReport = await PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync(compliantConn);
        defaultCompliantReport.IsCompliant.Should().BeTrue();

        var report = await PostgreSqlRolePrivilegeVerifier.EnsureLeastPrivilegeRoleAsync(
            compliantConn,
            new PostgreSqlRolePrivilegeOptions
            {
                RequiredRoleMembership = "app_user",
                CommandTimeoutSeconds = 0
            });

        report.IsCompliant.Should().BeTrue();
        report.CurrentRole.Should().Be("app_user");
        report.IsSuperuser.Should().BeFalse();
        report.CanBypassRls.Should().BeFalse();
        report.IsMemberOfRequiredRole.Should().BeTrue();
        report.ViolationReason.Should().BeNull();
    }

    [Fact]
    public async Task VerifyStrictRlsCatalogAsync_DefaultAndRelaxedOptions_AuditsAllNonExcludedTables()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PostgreSqlRlsDiagnostics.VerifyStrictRlsCatalogAsync(null!));

        object?[][] mixedRows =
        [
            ["migration", "schema_versions", false, false, false],
            ["pg_temp_3", "scratch_tbl", false, false, false],
            ["public", "legacy_unprotected", false, false, false],
            ["sales", "orders", false, false, false],
            ["billing", "invoices", true, false, true],
            ["identity", "users", true, true, false]
        ];

        var failingConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(CatalogColumns, mixedRows)
        };

        var result = await PostgreSqlRlsDiagnostics.VerifyStrictRlsCatalogAsync(failingConn);
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("PostgreSqlRls.CatalogAuditFailed");
        result.Error.Description.Should().Contain("public.legacy_unprotected (RLS disabled)");
        result.Error.Description.Should().Contain("sales.orders (RLS disabled)");
        result.Error.Description.Should().Contain("billing.invoices (missing FORCE ROW LEVEL SECURITY)");
        result.Error.Description.Should().Contain("identity.users (missing RESTRICTIVE policy)");
        result.Error.Description.Should().NotContain("migration.schema_versions");
        result.Error.Description.Should().NotContain("pg_temp_3.scratch_tbl");

        Func<Task> actEnsureFail = () => PostgreSqlRlsDiagnostics.EnsureStrictRlsCatalogAsync(failingConn);
        await actEnsureFail.Should().ThrowAsync<InvalidOperationException>();

        // Already-open connection with relaxed ForceRls/Restrictive and null ExcludedSchemas
        object?[][] rlsOnlyRows =
        [
            ["sales", "orders", true, false, false],
            ["outbox", "messages", true, true, true]
        ];
        var passingOpenConn = new FakeDbConnection
        {
            DataReaderFactory = _ => new FakeDbDataReader(CatalogColumns, rlsOnlyRows)
        };
        passingOpenConn.Open();

        var relaxedCatalogOpts = new PostgreSqlRlsCatalogAuditOptions
        {
            ExcludedSchemas = null!,
            RequireForceRls = false,
            RequireRestrictivePolicy = false
        };

        await PostgreSqlRlsDiagnostics.EnsureStrictRlsCatalogAsync(passingOpenConn, relaxedCatalogOpts);
    }
}
