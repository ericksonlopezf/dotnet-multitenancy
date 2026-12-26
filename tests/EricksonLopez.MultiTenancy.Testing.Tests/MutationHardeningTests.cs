// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.MultiTenancy.Testing.Tests;

public sealed class MutationHardeningTests
{
    [Fact]
    public async Task PostgresFixture_QuotesSegmentsDdlProperties_And_Builders_KillAllMutants()
    {
        // 1. Constructor guards & exposed properties
        ((Action)(() => _ = new MultiPlanePostgresContainerFixture("   ")))
            .Should().Throw<ArgumentException>()
            .WithMessage("*Admin connection string cannot be null or whitespace*");

        ((Action)(() => MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString("   ")))
            .Should().Throw<ArgumentException>()
            .WithMessage("*Base connection string cannot be null or whitespace*");

        var callbackCalled = false;
        await using (var fx = new MultiPlanePostgresContainerFixture(
            "Host=localhost;Port=5432;Username='admin_owner';Password=\"adm;pw\";Database=appdb;",
            appRoleName: "rls_app",
            appRolePassword: "safe_pw_123",
            disposeCallback: _ => { callbackCalled = true; return ValueTask.CompletedTask; }))
        {
            fx.AdminConnectionString.Should().Contain("admin_owner");
            fx.AppRoleName.Should().Be("rls_app");
            fx.AppRolePassword.Should().Be("safe_pw_123");
            fx.RuntimeConnectionString.Should().Be("Host=localhost;Port=5432;Database=appdb;Username=rls_app;Password=safe_pw_123");
        }
        callbackCalled.Should().BeTrue();

        // 2. BuildLeastPrivilegeRoleBootstrapSql exact DDL lines & error messages
        var ddl = MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql("app_worker", "pw_123", ["public", "billing"]);
        ddl.Should().Contain("GRANT USAGE ON SCHEMA \"public\" TO \"app_worker\";");
        ddl.Should().Contain("GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA \"public\" TO \"app_worker\";");
        ddl.Should().Contain("GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA \"public\" TO \"app_worker\";");
        ddl.Should().Contain("ALTER DEFAULT PRIVILEGES IN SCHEMA \"public\" GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO \"app_worker\";");
        ddl.Should().Contain("ALTER DEFAULT PRIVILEGES IN SCHEMA \"billing\" GRANT USAGE, SELECT ON SEQUENCES TO \"app_worker\";");

        ((Action)(() => MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql("postgres", "pw")))
            .Should().Throw<ArgumentException>().WithMessage("*cannot be the 'postgres' superuser*");
        ((Action)(() => MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql("bad-role!", "pw")))
            .Should().Throw<ArgumentException>().WithMessage("*Invalid PostgreSQL identifier*");
        ((Action)(() => MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql("app_user", "bad$pw")))
            .Should().Throw<ArgumentException>().WithMessage("*must not contain quotes, dollar signs, semicolons*");

        // 3. UnquoteValue & SplitConnectionStringSegments exact boundary cases
        MultiPlanePostgresContainerFixture.UnquoteValue("''").Should().BeEmpty();
        MultiPlanePostgresContainerFixture.UnquoteValue("\"\"").Should().BeEmpty();
        MultiPlanePostgresContainerFixture.UnquoteValue("'abc'").Should().Be("abc");
        MultiPlanePostgresContainerFixture.UnquoteValue("\"abc\"").Should().Be("abc");
        MultiPlanePostgresContainerFixture.UnquoteValue("'mismatched\"").Should().Be("'mismatched\"");
        MultiPlanePostgresContainerFixture.UnquoteValue("\"mismatched'").Should().Be("\"mismatched'");
        MultiPlanePostgresContainerFixture.UnquoteValue("x").Should().Be("x");

        ((Action)(() => MultiPlanePostgresContainerFixture.SplitConnectionStringSegments("Host=localhost;Password='unterminated")))
            .Should().Throw<ArgumentException>().WithMessage("*unterminated quoted value*");

        // Segments without '=', leading '=val', quoted admin role matching appRoleName
        var rewritten = MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString(
            "Host=127.0.0.1;;NoEquals;=LeadingEquals;UID=\"pg_owner\";PWD='s;e;c'",
            "tenant_app",
            "tenant_pw");
        rewritten.Should().Be("Host=127.0.0.1;Username=tenant_app;Password=tenant_pw");

        ((Action)(() => MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString("Host=localhost;User ID='same_role'", "same_role", "pw")))
            .Should().Throw<ArgumentException>().WithMessage("*cannot match the administrative/owner role*");

        // 4. MultiPlaneContextBuilder defaults & explicit overrides
        var defaultBuilderCtx = new MultiPlaneContextBuilder().Build();
        defaultBuilderCtx.CorrelationId.Should().NotBeNullOrWhiteSpace();
        defaultBuilderCtx.IsAuthenticated.Should().BeTrue();
        new MultiPlaneContextBuilder().AsUnauthenticated().Build().IsAuthenticated.Should().BeFalse();

        var explicitUser = Guid.NewGuid();
        var ctrlExplicit = new MultiPlaneContextBuilder().AsControlPlane(explicitUser).Build();
        ctrlExplicit.UserId.Should().Be(explicitUser);
        ctrlExplicit.IsAuthenticated.Should().BeTrue();

        var ctrlDefaultUser = new MultiPlaneContextBuilder().AsControlPlane().Build();
        ctrlDefaultUser.UserId.Should().NotBeNull().And.NotBe(Guid.Empty);

        var m2mCtx = new MultiPlaneContextBuilder().AsM2MPlane(TenantId.NewId(), Guid.NewGuid()).Build();
        m2mCtx.IsAuthenticated.Should().BeTrue();
    }
}
