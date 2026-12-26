// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

/// <summary>
/// Empirical challenger adversarial stress tests verifying:
/// 1. SQL injection immunity across session variables in SetCompanyRlsContextAsync and SetDualTenantContextAsync.
/// 2. Boolean isLocal formatting as strict 'true'/'false' literals (not 'True'/'False', '1'/'0', or quoted strings).
/// 3. Fail-closed security validation for Guid.Empty across all methods and overloads.
/// 4. Complete non-execution of SQL commands when fail-closed check trips.
/// </summary>
public sealed class AdversarialRlsInjectionAndFailClosedTests
{
    private static readonly Guid ValidCompanyId = Guid.Parse("12345678-1234-1234-1234-123456789abc");
    private static readonly Guid ValidTenantId = Guid.Parse("87654321-4321-4321-4321-cba987654321");

    [Theory]
    [InlineData("app.current_company_id'; DROP TABLE users; --")]
    [InlineData("app.current_company_id' OR 1=1 --")]
    [InlineData("app.current_company_id\"")]
    [InlineData("app.current_company_id\0")]
    [InlineData("app.current_company_id\r")]
    [InlineData("app.current_company_id\t")]
    [InlineData("app current_company_id")]
    [InlineData("app/current_company_id")]
    [InlineData("app\\current_company_id")]
    [InlineData("app$current_company_id")]
    [InlineData("app#current_company_id")]
    [InlineData("app;current_company_id")]
    [InlineData("app:current_company_id")]
    [InlineData("app<current_company_id>")]
    [InlineData("app.company\nDROP")]
    [InlineData("app.company\nSELECT 1;")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task SetCompanyRlsContextAsync_AdversarialSessionVariable_ThrowsArgumentException(string? maliciousVar)
    {
        var connection = new FakeDbConnection();

        var act = () => connection.SetCompanyRlsContextAsync(
            ValidCompanyId,
            sessionVariable: maliciousVar!);

        await act.Should().ThrowAsync<ArgumentException>();
        connection.Commands.Should().BeEmpty("no SQL commands must be issued when session variable validation fails");
    }

    [Theory]
    [InlineData("app.company; DROP TABLE users; --", "app.current_tenant_id")]
    [InlineData("app.current_company_id", "app.tenant'; DROP TABLE invoices; --")]
    [InlineData("app company", "app.current_tenant_id")]
    [InlineData("app.current_company_id", "app tenant")]
    [InlineData("", "app.current_tenant_id")]
    [InlineData("app.current_company_id", "")]
    [InlineData(null, "app.current_tenant_id")]
    [InlineData("app.current_company_id", null)]
    public async Task SetDualTenantContextAsync_AdversarialSessionVariables_ThrowsArgumentException(
        string? companyVar,
        string? tenantVar)
    {
        var connection = new FakeDbConnection();

        var act = () => connection.SetDualTenantContextAsync(
            ValidCompanyId,
            ValidTenantId,
            isLocal: false,
            transaction: null,
            companySessionVariable: companyVar!,
            tenantSessionVariable: tenantVar!);

        await act.Should().ThrowAsync<ArgumentException>();
        connection.Commands.Should().BeEmpty("no SQL commands must be issued when session variable validation fails");
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public async Task SetCompanyRlsContextAsync_IsLocalFormatting_EmitsStrictPostgreSqlBooleanLiteral(
        bool isLocal,
        string expectedLiteral)
    {
        var connection = new FakeDbConnection();
        var tx = isLocal ? new FakeDbTransaction(connection, IsolationLevel.ReadCommitted) : null;

        await connection.SetCompanyRlsContextAsync(ValidCompanyId, isLocal: isLocal, transaction: tx);

        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be($"SELECT set_config('app.current_company_id', @CompanyId, {expectedLiteral});");
        cmd.CommandText.Should().NotContain($"'{expectedLiteral}'", "PostgreSQL set_config 3rd argument is_local must be boolean literal, not string");
        cmd.CommandText.Should().NotContain(isLocal ? "True" : "False", "Must be lowercase invariant boolean representation");
        cmd.Parameters["CompanyId"].Value.Should().Be(ValidCompanyId.ToString());
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public async Task SetDualTenantContextAsync_IsLocalFormatting_EmitsStrictPostgreSqlBooleanLiteral(
        bool isLocal,
        string expectedLiteral)
    {
        var connection = new FakeDbConnection();
        var tx = isLocal ? new FakeDbTransaction(connection, IsolationLevel.ReadCommitted) : null;

        await connection.SetDualTenantContextAsync(ValidCompanyId, ValidTenantId, isLocal: isLocal, transaction: tx);

        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be(
            $"SELECT set_config('app.current_company_id', @CompanyId, {expectedLiteral}), set_config('app.current_tenant_id', @TenantId, {expectedLiteral});");
        cmd.CommandText.Should().NotContain($"'{expectedLiteral}'");
        cmd.CommandText.Should().NotContain(isLocal ? "True" : "False");
        cmd.Parameters["CompanyId"].Value.Should().Be(ValidCompanyId.ToString());
        cmd.Parameters["TenantId"].Value.Should().Be(ValidTenantId.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetCompanyRlsContextAsync_GuidEmpty_FailClosedTrue_ThrowsUnconditionallyWithoutExecutingSql(bool isLocal)
    {
        var connection = new FakeDbConnection();

        var act = () => connection.SetCompanyRlsContextAsync(Guid.Empty, isLocal: isLocal, failClosed: true);

        await act.Should().ThrowAsync<TenantNotFoundException>()
            .WithMessage("Company identifier is empty. Cannot establish RLS context in fail-closed mode.");

        connection.Commands.Should().BeEmpty("fail-closed mode must prevent ANY database command execution");
        connection.State.Should().Be(ConnectionState.Closed, "connection must not be opened if fail-closed check trips");
    }

    [Fact]
    public async Task PostgreSqlTenantSessionContext_BothEmpty_FailClosedTrue_ThrowsUnconditionallyWithoutExecutingSql()
    {
        var connection = new FakeDbConnection();
        var sessionContext = new PostgreSqlTenantSessionContext(failClosed: true);

        var act = () => sessionContext.SetSessionContextAsync(connection, Guid.Empty, Guid.Empty).AsTask();

        await act.Should().ThrowAsync<TenantNotFoundException>()
            .WithMessage("Tenant or Company identifier is empty. Cannot establish RLS context in fail-closed mode.");

        connection.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task PostgreSqlTenantSessionContext_TenantEmpty_CompanyNull_FailClosedTrue_ThrowsTenantNotFoundException()
    {
        var connection = new FakeDbConnection();
        var sessionContext = new PostgreSqlTenantSessionContext(failClosed: true);

        var act = () => sessionContext.SetSessionContextAsync(connection, Guid.Empty, companyId: null).AsTask();

        await act.Should().ThrowAsync<TenantNotFoundException>()
            .WithMessage("Tenant or Company identifier is empty. Cannot establish RLS context in fail-closed mode.");

        connection.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task PostgreSqlTenantSessionContext_TenantValid_CompanyNull_ClearsCompanyGucWithoutFabricatingTenantId()
    {
        var connection = new FakeDbConnection();
        var sessionContext = new PostgreSqlTenantSessionContext(failClosed: true);

        await sessionContext.SetSessionContextAsync(connection, ValidTenantId, companyId: null, isLocal: false);

        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be("SELECT set_config('app.current_company_id', @CompanyId, false), set_config('app.current_tenant_id', @TenantId, false);");
        cmd.Parameters["CompanyId"].Value.Should().Be(string.Empty, "when companyId is null, app.current_company_id must clear to empty string rather than fabricating tenantId");
        cmd.Parameters["TenantId"].Value.Should().Be(ValidTenantId.ToString());
    }
}
