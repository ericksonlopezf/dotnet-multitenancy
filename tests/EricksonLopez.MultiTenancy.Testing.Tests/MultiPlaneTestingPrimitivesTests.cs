// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MultiPlaneTestingPrimitivesTests
{
    private static readonly Guid ValidTenantGuid = Guid.Parse("11111111-1111-7000-8000-000000000001");
    private static readonly TenantId ValidTenantId = new(ValidTenantGuid);
    private static readonly Guid ValidCompanyGuid = Guid.Parse("22222222-2222-7000-8000-000000000002");
    private static readonly Guid ValidBranchGuid = Guid.Parse("33333333-3333-7000-8000-000000000003");
    private static readonly Guid ValidUserGuid = Guid.Parse("44444444-4444-7000-8000-000000000004");
    private static readonly Guid ValidSpGuid = Guid.Parse("55555555-5555-7000-8000-000000000005");

    [Fact]
    public void MultiPlaneContextBuilder_AllPlanesDefaultAndExplicitIdentities_BuildsExpectedContexts()
    {
        var defaultControl = new MultiPlaneContextBuilder().AsControlPlane().Build();
        defaultControl.UserId.Should().NotBeNull();
        defaultControl.HasTenantContext.Should().BeFalse();
        defaultControl.OrganizationUnitId.Should().BeNull();
        defaultControl.HasCompanyContext.Should().BeFalse();
        defaultControl.HasOrganizationUnitContext.Should().BeFalse();

        var explicitControl = new MultiPlaneContextBuilder()
            .AsControlPlane(ValidUserGuid)
            .WithCorrelationId("ctrl-1")
            .Build();
        explicitControl.Plane.Should().Be(ExecutionPlane.Control);
        explicitControl.TenantId.IsEmpty.Should().BeTrue();
        explicitControl.UserId.Should().Be(ValidUserGuid);
        explicitControl.CorrelationId.Should().Be("ctrl-1");

        var defaultTenant = new MultiPlaneContextBuilder().AsTenantPlane(ValidTenantId).Build();
        defaultTenant.UserId.Should().NotBeNull();
        defaultTenant.HasTenantContext.Should().BeTrue();

        var emptyCompanyTenant = new MultiPlaneContextBuilder()
            .AsTenantPlane(ValidTenantId, ValidUserGuid)
            .WithCompanyId(Guid.Empty)
            .Build();
        emptyCompanyTenant.HasCompanyContext.Should().BeFalse();
        emptyCompanyTenant.HasOrganizationUnitContext.Should().BeFalse();

        var customTenant = new MultiPlaneContextBuilder()
            .AsTenantPlane(ValidTenantId, ValidUserGuid)
            .WithCompanyId(ValidCompanyGuid)
            .WithBranchId(ValidBranchGuid)
            .AsBackgroundExecution()
            .Build();
        customTenant.Plane.Should().Be(ExecutionPlane.Tenant);
        customTenant.TenantId.Should().Be(ValidTenantId);
        customTenant.CompanyId.Should().Be(ValidCompanyGuid);
        customTenant.OrganizationUnitId.Should().Be(ValidCompanyGuid);
        customTenant.HasCompanyContext.Should().BeTrue();
        customTenant.HasOrganizationUnitContext.Should().BeTrue();
        customTenant.BranchId.Should().Be(ValidBranchGuid);
        customTenant.IsBackgroundExecution.Should().BeTrue();

        var defaultHolding = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid)
            .Build();
        defaultHolding.UserId.Should().NotBeNull();
        defaultHolding.HasCompanyContext.Should().BeTrue();

        var explicitHolding = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid, ValidBranchGuid, ValidUserGuid)
            .Build();
        explicitHolding.UserId.Should().Be(ValidUserGuid);
        explicitHolding.BranchId.Should().Be(ValidBranchGuid);

        var m2m = new MultiPlaneContextBuilder()
            .AsM2MPlane(ValidTenantId, ValidSpGuid, ValidCompanyGuid)
            .Build();
        m2m.Plane.Should().Be(ExecutionPlane.M2M);
        m2m.ServicePrincipalId.Should().Be(ValidSpGuid);
        m2m.UserId.Should().BeNull();

        var bootstrap = new MultiPlaneContextBuilder()
            .AsBootstrapPlane()
            .Build();
        bootstrap.Plane.Should().Be(ExecutionPlane.Bootstrap);
        bootstrap.IsBackgroundExecution.Should().BeTrue();
        bootstrap.IsAuthenticated.Should().BeFalse();

        var unauth = new MultiPlaneContextBuilder()
            .AsUnauthenticated()
            .Build();
        unauth.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public async Task MT_TEST_0003_TestMultiPlaneContext_AsyncLocalIsolationOutOfOrderDisposeAndResetEpoch()
    {
        var baseCtx = new MultiPlaneContextBuilder().AsControlPlane(ValidUserGuid).Build();
        baseCtx.Current.Should().BeSameAs(baseCtx);

        Assert.Throws<ArgumentNullException>(() => baseCtx.BeginScope(null!));

        var scopedA = new MultiPlaneContextBuilder().AsTenantPlane(ValidTenantId).Build();
        var scopedB = new MultiPlaneContextBuilder().AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid).Build();

        // Out-of-order disposal unwinds deterministically to baseCtx
        var s1 = baseCtx.BeginScope(scopedA);
        var s2 = baseCtx.BeginScope(scopedB);
        baseCtx.Current.Should().BeSameAs(scopedB);

        s1.Dispose();
        baseCtx.Current.Should().BeSameAs(scopedB);

        s2.Dispose();
        s2.Dispose();
        baseCtx.Current.Should().BeSameAs(baseCtx);

        // Concurrent tasks sharing a single TestMultiPlaneContext instance observe strict AsyncLocal isolation
        var tasks = Enumerable.Range(0, 32).Select(async _ =>
        {
            var perTaskTenantId = TenantId.NewId();
            var perTaskCtx = new MultiPlaneContextBuilder().AsTenantPlane(perTaskTenantId).Build();
            using var scope = baseCtx.BeginScope(perTaskCtx);
            await Task.Yield();
            baseCtx.Current.TenantId.Should().Be(perTaskTenantId);
            await Task.Yield();
            baseCtx.Current.TenantId.Should().Be(perTaskTenantId);
        });
        await Task.WhenAll(tasks);
        baseCtx.Current.Should().BeSameAs(baseCtx);

        // Reset() invalidates active scopes across epochs and clears base properties
        using var staleScope = baseCtx.BeginScope(scopedB);
        baseCtx.Current.Should().BeSameAs(scopedB);

        baseCtx.Reset();
        baseCtx.Current.Should().BeSameAs(baseCtx);
        baseCtx.Plane.Should().Be(ExecutionPlane.Unspecified);
        baseCtx.TenantId.IsEmpty.Should().BeTrue();
        baseCtx.CompanyId.Should().BeNull();
        baseCtx.BranchId.Should().BeNull();
        baseCtx.UserId.Should().BeNull();
        baseCtx.ServicePrincipalId.Should().BeNull();
        baseCtx.CorrelationId.Should().BeNull();
        baseCtx.IsAuthenticated.Should().BeFalse();
        baseCtx.IsBackgroundExecution.Should().BeFalse();
    }
}
