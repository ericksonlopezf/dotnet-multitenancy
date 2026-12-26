// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

public sealed class UnifiedMultiPlaneRlsExtensionsTests
{
    [Fact]
    public async Task ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync_ExecutesSingle1RttTransactionLocalSetConfigBatch()
    {
        var tenantGuid = Guid.Parse("11111111-1111-7000-8000-000000000010");
        var companyGuid = Guid.Parse("22222222-2222-7000-8000-000000000020");
        var branchGuid = Guid.Parse("33333333-3333-7000-8000-000000000030");
        var userGuid = Guid.Parse("44444444-4444-7000-8000-000000000040");

        using var conn = new FakeDbConnection();
        conn.Open();
        using var tx = new FakeDbTransaction(conn, IsolationLevel.ReadCommitted);

        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(new TenantId(tenantGuid), companyGuid, userId: userGuid, branchId: branchGuid)
            .Build();
        var branchCtx = new StubBranchContext
        {
            BranchId = branchGuid,
            AllBranchesAllowed = false,
            AllowedBranchIds = [branchGuid]
        };

        await conn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(tx, ctx, branchCtx);

        conn.Commands.Should().ContainSingle();
        var cmd = conn.Commands[0];
        cmd.Transaction.Should().BeSameAs(tx);
        cmd.CommandText.Should().NotContain("false");
        cmd.CommandText.Should().Contain("set_config('app.current_plane', @Plane, true)");
        cmd.CommandText.Should().Contain("set_config('app.current_tenant_id', @TenantId, true)");
        cmd.CommandText.Should().Contain("set_config('app.current_company_id', @CompanyId, true)");
        cmd.CommandText.Should().Contain("set_config('app.current_branch_id', @BranchId, true)");
        cmd.CommandText.Should().Contain("set_config('app.all_branches_allowed', @AllBranches, true)");
        cmd.CommandText.Should().Contain("set_config('app.current_branch_ids', @BranchIds, true)");

        cmd.Parameters["Plane"].Value.Should().Be("TENANT");
        cmd.Parameters["TenantId"].Value.Should().Be(tenantGuid.ToString("D"));
        cmd.Parameters["CompanyId"].Value.Should().Be(companyGuid.ToString("D"));
        cmd.Parameters["BranchId"].Value.Should().Be(branchGuid.ToString("D"));
        cmd.Parameters["AllBranches"].Value.Should().Be("false");
        cmd.Parameters["BranchIds"].Value.Should().Be(branchGuid.ToString("D"));
    }

    [Fact]
    public async Task ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync_NullTransaction_ThrowsInvalidOperationException()
    {
        using var conn = new FakeDbConnection();
        conn.Open();
        var ctx = MultiPlaneExecutionContext.ForControlPlane();

        var act = async () => await conn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(null!, ctx);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }
}
