// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

public sealed class AdversarialEmpiricalDualTenantTests
{
    private static readonly Guid ValidCompanyId = Guid.Parse("aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb");
    private static readonly Guid ValidTenantId = Guid.Parse("cccccccc-4444-5555-6666-dddddddddddd");

    [Fact]
    public async Task SetDualTenantContextAsync_SingleRoundtrip_ExecutesStrictlyOneCommand()
    {
        var connection = new FakeDbConnection();
        var tx = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);

        await connection.SetDualTenantContextAsync(ValidCompanyId, ValidTenantId, tx);

        connection.Commands.Should().HaveCount(1, "dual-tenant context must be established in a single roundtrip SQL execution");
        var cmd = connection.Commands.Single();
        cmd.CommandText.Should().Be(
            "SELECT set_config('app.current_company_id', @CompanyId, true), set_config('app.current_tenant_id', @TenantId, true);",
            "the single command must set both company and tenant session variables atomically with is_local=true");
    }

    [Fact]
    public async Task SetDualTenantContextAsync_ParameterInjection_BindsCanonicalUuidStringsSafely()
    {
        var connection = new FakeDbConnection();
        var tx = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);

        await connection.SetDualTenantContextAsync(ValidCompanyId, ValidTenantId, tx);

        var cmd = connection.Commands.Single();
        cmd.Parameters.Count.Should().Be(2);
        cmd.Parameters.Contains("CompanyId").Should().BeTrue();
        cmd.Parameters.Contains("TenantId").Should().BeTrue();

        cmd.Parameters["CompanyId"].Value.Should().Be(ValidCompanyId.ToString());
        cmd.Parameters["TenantId"].Value.Should().Be(ValidTenantId.ToString());

        // Verify that raw UUID strings are NOT directly concatenated into the SQL text
        cmd.CommandText.Should().NotContain(ValidCompanyId.ToString());
        cmd.CommandText.Should().NotContain(ValidTenantId.ToString());
    }

    [Theory]
    [InlineData(true, true)]   // Both Guid.Empty
    [InlineData(true, false)]  // CompanyId is Guid.Empty, TenantId is valid
    [InlineData(false, true)]  // CompanyId is valid, TenantId is Guid.Empty
    [InlineData(false, false)] // Both valid
    public async Task SetDualTenantContextAsync_GuidEmptyHandling_EvaluatesToExpectedParameterValues(
        bool companyEmpty,
        bool tenantEmpty)
    {
        var connection = new FakeDbConnection();
        var tx = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);
        var companyId = companyEmpty ? Guid.Empty : ValidCompanyId;
        var tenantId = tenantEmpty ? Guid.Empty : ValidTenantId;

        await connection.SetDualTenantContextAsync(companyId, tenantId, tx);

        var cmd = connection.Commands.Single();
        var expectedCompanyValue = companyEmpty ? string.Empty : ValidCompanyId.ToString();
        var expectedTenantValue = tenantEmpty ? string.Empty : ValidTenantId.ToString();

        cmd.Parameters["CompanyId"].Value.Should().Be(expectedCompanyValue);
        cmd.Parameters["TenantId"].Value.Should().Be(expectedTenantValue);
    }

    [Fact]
    public async Task SetDualTenantContextAsync_ClosedConnectionGuard_OpensConnectionAutomatically()
    {
        var connection = new FakeDbConnection();
        var tx = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);
        connection.State.Should().Be(ConnectionState.Closed);

        await connection.SetDualTenantContextAsync(ValidCompanyId, ValidTenantId, tx);

        connection.State.Should().Be(ConnectionState.Open, "SetDualTenantContextAsync must automatically open closed connections");
        connection.Commands.Should().HaveCount(1);
    }

    [Fact]
    public async Task SetDualTenantContextAsync_OpenConnection_ExecutesWithoutReopening()
    {
        var connection = new FakeDbConnection();
        connection.Open();
        var tx = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);
        connection.State.Should().Be(ConnectionState.Open);

        await connection.SetDualTenantContextAsync(ValidCompanyId, ValidTenantId, tx);

        connection.State.Should().Be(ConnectionState.Open);
        connection.Commands.Should().HaveCount(1);
    }

    [Fact]
    public async Task SetDualTenantContextAsync_CancellationTokenPropagation_ThrowsOperationCanceledException()
    {
        var connection = new FakeDbConnection();
        var tx = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => connection.SetDualTenantContextAsync(ValidCompanyId, ValidTenantId, tx, cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        connection.Commands.Should().BeEmpty("no commands should execute when cancellation token is pre-cancelled");
    }

    [Fact]
    public async Task SetDualTenantContextAsync_ThreeArgWithoutTransaction_FailsClosedPerAdr009()
    {
        var connection = new FakeDbConnection();

        var act = () => connection.SetDualTenantContextAsync(ValidCompanyId, ValidTenantId);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*isLocal = true*DbTransaction*");
        connection.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task SetDualTenantContextAsync_WithActiveTransaction_BindsTransactionCorrectly()
    {
        var connection = new FakeDbConnection();
        connection.Open();
        var transaction = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);

        await connection.SetDualTenantContextAsync(ValidCompanyId, ValidTenantId, transaction);

        var cmd = connection.Commands.Single();
        cmd.Transaction.Should().BeSameAs(transaction);
    }

    [Theory]
    [InlineData("app.current_company; DROP TABLE users;--")]
    [InlineData("app.company' OR 1=1--")]
    [InlineData("app company")]
    [InlineData("app/company")]
    [InlineData("app\\company")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SetDualTenantContextAsync_AdversarialCompanySessionVariable_ThrowsArgumentException(string maliciousVar)
    {
        var connection = new FakeDbConnection();

        var act = () => connection.SetDualTenantContextAsync(
            ValidCompanyId,
            ValidTenantId,
            transaction: null,
            companySessionVariable: maliciousVar);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData("app.current_tenant; DROP TABLE users;--")]
    [InlineData("app.tenant' OR 1=1--")]
    [InlineData("app tenant")]
    [InlineData("app/tenant")]
    [InlineData("app\\tenant")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SetDualTenantContextAsync_AdversarialTenantSessionVariable_ThrowsArgumentException(string maliciousVar)
    {
        var connection = new FakeDbConnection();

        var act = () => connection.SetDualTenantContextAsync(
            ValidCompanyId,
            ValidTenantId,
            transaction: null,
            tenantSessionVariable: maliciousVar);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task BeginDualTenantTransactionAsync_RollbackOnFailure_GuaranteesAtomicity()
    {
        var connection = new FakeDbConnection();

        var act = () => connection.BeginDualTenantTransactionAsync(
            ValidCompanyId,
            ValidTenantId,
            companySessionVariable: "malicious var with spaces");

        await act.Should().ThrowAsync<ArgumentException>();

        var transaction = connection.Transactions.Single();
        transaction.IsRolledBack.Should().BeTrue("failed context setup must trigger transaction rollback");
        transaction.IsDisposed.Should().BeTrue("transaction must be disposed after rollback failure");
    }

    [Fact]
    public async Task BeginDualTenantTransactionAsync_SuccessfulExecution_EstablishesContextWithinActiveTransaction()
    {
        var connection = new FakeDbConnection();

        var transaction = await connection.BeginDualTenantTransactionAsync(
            ValidCompanyId,
            ValidTenantId,
            IsolationLevel.Serializable);

        connection.State.Should().Be(ConnectionState.Open);
        transaction.IsolationLevel.Should().Be(IsolationLevel.Serializable);

        var cmd = connection.Commands.Single();
        cmd.Transaction.Should().BeSameAs(transaction);
        cmd.Parameters["CompanyId"].Value.Should().Be(ValidCompanyId.ToString());
        cmd.Parameters["TenantId"].Value.Should().Be(ValidTenantId.ToString());
    }
}
