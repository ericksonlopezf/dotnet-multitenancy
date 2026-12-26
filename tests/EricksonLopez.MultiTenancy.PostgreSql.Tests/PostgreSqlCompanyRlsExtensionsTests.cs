// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public class PostgreSqlCompanyRlsExtensionsTests
{
    private static readonly Guid TestCompanyId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid TestTenantId = Guid.Parse("66666666-7777-8888-9999-000000000000");

    [Fact]
    public async Task SetCompanyRlsContextAsync_NullConnection_ThrowsArgumentNullException()
    {
        FakeDbConnection connection = null!;
        var act = () => connection.SetCompanyRlsContextAsync(TestCompanyId);
        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("connection");
    }

    [Fact]
    public async Task SetCompanyRlsContextAsync_InvalidSessionVariable_ThrowsArgumentException()
    {
        var connection = new FakeDbConnection();
        var act = () => connection.SetCompanyRlsContextAsync(TestCompanyId, sessionVariable: "invalid var name; DROP TABLE");
        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("sessionVariable");
    }

    [Fact]
    public async Task SetCompanyRlsContextAsync_With_Empty_CompanyId_And_FailClosed_True_Should_Throw_TenantNotFoundException()
    {
        var connection = new FakeDbConnection();
        var act = () => connection.SetCompanyRlsContextAsync(Guid.Empty, failClosed: true);
        (await act.Should().ThrowAsync<TenantNotFoundException>())
            .WithMessage("Company identifier is empty. Cannot establish RLS context in fail-closed mode.");
    }

    [Fact]
    public async Task SetCompanyRlsContextAsync_With_Empty_CompanyId_And_FailClosed_False_Should_Execute_With_Empty_String()
    {
        var connection = new FakeDbConnection();
        await connection.SetCompanyRlsContextAsync(Guid.Empty, isLocal: false, failClosed: false);

        connection.Commands.Should().HaveCount(1);
        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be("SELECT set_config('app.current_company_id', @CompanyId, false);");
        cmd.Parameters["CompanyId"].Value.Should().Be(string.Empty);
    }

    [Fact]
    public async Task SetCompanyRlsContextAsync_With_Valid_CompanyId_Should_Execute_Expected_SetConfig()
    {
        var connection = new FakeDbConnection();
        await connection.SetCompanyRlsContextAsync(TestCompanyId, isLocal: false);

        connection.Commands.Should().HaveCount(1);
        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be("SELECT set_config('app.current_company_id', @CompanyId, false);");
        cmd.Parameters["CompanyId"].Value.Should().Be(TestCompanyId.ToString());
    }

    [Fact]
    public async Task SetCompanyRlsContextAsync_With_IsLocal_True_Should_Execute_Local_SetConfig()
    {
        var connection = new FakeDbConnection();
        var tx = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);
        await connection.SetCompanyRlsContextAsync(TestCompanyId, isLocal: true, transaction: tx);

        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be("SELECT set_config('app.current_company_id', @CompanyId, true);");
        cmd.Parameters["CompanyId"].Value.Should().Be(TestCompanyId.ToString());
        cmd.Transaction.Should().BeSameAs(tx);
    }

    [Fact]
    public async Task SetDualTenantContextAsync_With_IsLocal_False_Should_Execute_Expected_SetConfig()
    {
        var connection = new FakeDbConnection();
        await connection.SetDualTenantContextAsync(TestCompanyId, TestTenantId, isLocal: false);

        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be("SELECT set_config('app.current_company_id', @CompanyId, false), set_config('app.current_tenant_id', @TenantId, false);");
        cmd.Parameters["CompanyId"].Value.Should().Be(TestCompanyId.ToString());
        cmd.Parameters["TenantId"].Value.Should().Be(TestTenantId.ToString());
    }

    [Fact]
    public async Task SetDualTenantContextAsync_With_IsLocal_True_Should_Execute_Expected_SetConfig()
    {
        var connection = new FakeDbConnection();
        var tx = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);
        await connection.SetDualTenantContextAsync(TestCompanyId, TestTenantId, isLocal: true, transaction: tx);

        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be("SELECT set_config('app.current_company_id', @CompanyId, true), set_config('app.current_tenant_id', @TenantId, true);");
        cmd.Parameters["CompanyId"].Value.Should().Be(TestCompanyId.ToString());
        cmd.Parameters["TenantId"].Value.Should().Be(TestTenantId.ToString());
        cmd.Transaction.Should().BeSameAs(tx);
    }

    [Fact]
    public async Task PostgreSqlTenantSessionContext_SetSessionContextAsync_Should_Execute_Expected_Variables()
    {
        var connection = new FakeDbConnection();
        var sessionContext = new PostgreSqlTenantSessionContext();

        await sessionContext.SetSessionContextAsync(connection, TestTenantId, TestCompanyId, isLocal: false);

        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be("SELECT set_config('app.current_company_id', @CompanyId, false), set_config('app.current_tenant_id', @TenantId, false);");
        cmd.Parameters["CompanyId"].Value.Should().Be(TestCompanyId.ToString());
        cmd.Parameters["TenantId"].Value.Should().Be(TestTenantId.ToString());
    }

    [Fact]
    public async Task PostgreSqlTenantSessionContext_SetSessionContextAsync_Empty_FailClosed_ThrowsTenantNotFoundException()
    {
        var connection = new FakeDbConnection();
        var sessionContext = new PostgreSqlTenantSessionContext(failClosed: true);

        var act = () => sessionContext.SetSessionContextAsync(connection, Guid.Empty, Guid.Empty).AsTask();
        await act.Should().ThrowAsync<TenantNotFoundException>()
            .WithMessage("Tenant or Company identifier is empty. Cannot establish RLS context in fail-closed mode.");
    }

    [Fact]
    public async Task PostgreSqlTenantSessionContext_ResetSessionContextAsync_Should_Execute_Empty_Variables()
    {
        var connection = new FakeDbConnection();
        var sessionContext = new PostgreSqlTenantSessionContext();

        await sessionContext.ResetSessionContextAsync(connection, isLocal: false);

        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be("SELECT set_config('app.current_company_id', @CompanyId, false), set_config('app.current_tenant_id', @TenantId, false);");
        cmd.Parameters["CompanyId"].Value.Should().Be(string.Empty);
        cmd.Parameters["TenantId"].Value.Should().Be(string.Empty);
    }
}
