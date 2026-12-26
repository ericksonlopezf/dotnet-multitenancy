// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.MultiTenancy.Testing.Tests;

public sealed class MultiPlanePostgresContainerFixtureTests
{
    [Fact]
    public void BuildLeastPrivilegeRoleBootstrapSql_EnforcesNoSuperuserAndNoBypassRlsAndRejectsPostgresRole()
    {
        var fixture = new MultiPlanePostgresContainerFixture(
            "Host=localhost;Port=5432;Database=testdb;Username=postgres;Password=postgres");

        fixture.AdminConnectionString.Should().Contain("Username=postgres");
        fixture.AppRoleName.Should().Be("app_user");
        fixture.AppRolePassword.Should().NotBeNullOrWhiteSpace();
        fixture.RuntimeConnectionString.Should().Contain("Username=app_user");
        fixture.RuntimeConnectionString.Should().NotContain("Username=postgres");

        var ddl = MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql(
            "app_user",
            "s3cr3t_test",
            ["public", "outbox"]);

        ddl.Should().Contain("DO $elmt_bootstrap$");
        ddl.Should().Contain("NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE");
        ddl.Should().Contain("GRANT USAGE ON SCHEMA \"outbox\" TO \"app_user\";");

        var defaultSchemaDdl = MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql();
        defaultSchemaDdl.Should().Contain("GRANT USAGE ON SCHEMA \"public\" TO \"app_user\";");

        var emptySchemasDdl = MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql(schemas: []);
        emptySchemasDdl.Should().Contain("GRANT USAGE ON SCHEMA \"public\" TO \"app_user\";");

        var act = () => new MultiPlanePostgresContainerFixture("Host=localhost;Database=db", appRoleName: "postgres");
        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("p@ss$word")]
    [InlineData("$$; ALTER ROLE app_user SUPERUSER; --")]
    [InlineData("$elmt_bootstrap$; DROP SCHEMA public CASCADE; --")]
    [InlineData("pass'word")]
    [InlineData("pass\"word")]
    [InlineData("pass;Host=attacker.internal")]
    [InlineData("pass\r\nword")]
    [InlineData("pass\0word")]
    public void MT_TEST_0001_MaliciousOrEmptyAppRolePassword_IsRejectedAcrossAllEntryPoints(string? badPassword)
    {
        var actCtor = () => new MultiPlanePostgresContainerFixture(
            "Host=localhost;Database=testdb;Username=postgres;Password=postgres",
            appRolePassword: badPassword!);
        actCtor.Should().Throw<ArgumentException>();

        var actDdl = () => MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql(
            "app_user",
            badPassword!);
        actDdl.Should().Throw<ArgumentException>();

        var actConnStr = () => MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString(
            "Host=localhost;Database=testdb;Username=postgres;Password=postgres",
            "app_user",
            badPassword!);
        actConnStr.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("123_invalid")]
    [InlineData("app-user")]
    [InlineData("app_user; DROP ROLE postgres;")]
    [InlineData("POSTGRES")]
    public void MT_TEST_0001_InvalidRoleOrSchemaIdentifiers_AreRejected(string badRole)
    {
        var actRole = () => MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql(badRole, "safe_pass_1");
        actRole.Should().Throw<ArgumentException>();

        if (!string.Equals(badRole, "POSTGRES", StringComparison.OrdinalIgnoreCase))
        {
            var actSchema = () => MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql(
                "app_user",
                "safe_pass_1",
                [badRole]);
            actSchema.Should().Throw<ArgumentException>();
        }
    }

    [Fact]
    public void MT_TEST_0001_BuildRuntimeConnectionString_HandlesQuotedValuesAliasesAndRejectsAdminRoleReuse()
    {
        var actEmptyCtor = () => new MultiPlanePostgresContainerFixture("   ");
        actEmptyCtor.Should().Throw<ArgumentException>();

        var actEmptyBase = () => MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString("   ");
        actEmptyBase.Should().Throw<ArgumentException>();

        // Quoted password containing semicolons and escaped quotes must be stripped cleanly without corrupting segments
        var rewrittenSingleQuote = MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString(
            "Host=localhost;Database=erp;User ID='owner_admin';PWD='old;''quoted'';pwd';Application Name=\"mt;test\";MalformedFlag",
            "rls_worker",
            "clean_secret_1");
        rewrittenSingleQuote.Should().Contain("Host=localhost");
        rewrittenSingleQuote.Should().Contain("Application Name=\"mt;test\"");
        rewrittenSingleQuote.Should().Contain("Username=rls_worker");
        rewrittenSingleQuote.Should().Contain("Password=clean_secret_1");
        rewrittenSingleQuote.Should().NotContain("owner_admin");
        rewrittenSingleQuote.Should().NotContain("quoted");

        // All username/password aliases recognized andadmin role reuse rejected fail-closed
        foreach (var alias in new[] { "Username=migration_owner", "User ID=migration_owner", "UserId=migration_owner", "UID=\"migration_owner\"", "User=migration_owner" })
        {
            var actSameAsAdmin = () => MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString(
                $"Host=localhost;Database=erp;{alias};Password=admin_pw",
                appRoleName: "MIGRATION_OWNER",
                appRolePassword: "safe_pw");
            actSameAsAdmin.Should().Throw<ArgumentException>();
        }

        // Unterminated quote fails closed
        var actUnterminated = () => MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString(
            "Host=localhost;Password='unterminated",
            "app_user",
            "safe_pw");
        actUnterminated.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task ProvisionLeastPrivilegeRoleAsync_And_DisposeAsync_ExecuteBootstrapAndDisposeCallbacks()
    {
        var callbackInvoked = false;
        await using (var fixture = new MultiPlanePostgresContainerFixture(
            "Host=localhost;Database=testdb;Username=postgres;Password=postgres",
            disposeCallback: _ =>
            {
                callbackInvoked = true;
                return ValueTask.CompletedTask;
            }))
        {
            await Assert.ThrowsAsync<ArgumentNullException>(() => fixture.ProvisionLeastPrivilegeRoleAsync(null!));

            using var closedConn = new FakeDbConnection();
            closedConn.State.Should().Be(ConnectionState.Closed);

            await fixture.ProvisionLeastPrivilegeRoleAsync(closedConn, ["public", "billing"]);

            closedConn.State.Should().Be(ConnectionState.Open);
            closedConn.Commands.Should().ContainSingle();
            closedConn.Commands[0].CommandText.Should().Contain("NOBYPASSRLS");
            closedConn.Commands[0].CommandText.Should().Contain("\"billing\"");

            // Already-open connection branch
            await fixture.ProvisionLeastPrivilegeRoleAsync(closedConn);
            closedConn.Commands.Should().HaveCount(2);
        }

        callbackInvoked.Should().BeTrue();

        // DisposeAsync without callback is a safe no-op
        var noCallbackFixture = new MultiPlanePostgresContainerFixture("Host=localhost;Database=testdb");
        await noCallbackFixture.DisposeAsync();
    }
}
