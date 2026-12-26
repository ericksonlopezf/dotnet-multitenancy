// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using AwesomeAssertions;
using Dapper;
using EricksonLopez.MultiTenancy.Testing;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.Dapper.Tests;

public sealed class MultiPlaneDapperExtensionsTests
{
    private static readonly Guid ValidTenantGuid = Guid.Parse("11111111-1111-7000-8000-000000000001");
    private static readonly TenantId ValidTenantId = new(ValidTenantGuid);
    private static readonly Guid ValidCompanyGuid = Guid.Parse("22222222-2222-7000-8000-000000000002");
    private static readonly Guid ValidBranchGuid = Guid.Parse("33333333-3333-7000-8000-000000000003");

    [Fact]
    public void WithRequiredCompany_NullMissingInconsistentAndValidContexts_EnforcesNonEmptyCompanyId()
    {
        DynamicParameters? nullParams = null;
        var ctx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid)
            .Build();

        var actNullParams = () => nullParams!.WithRequiredCompany(ctx);
        actNullParams.Should().Throw<ArgumentNullException>().WithParameterName("parameters");

        var actNullCtx = () => new DynamicParameters().WithRequiredCompany(null!);
        actNullCtx.Should().Throw<ArgumentNullException>().WithParameterName("companyContext");

        var missingCompanyCtx = new MultiPlaneContextBuilder().AsTenantPlane(ValidTenantId).Build();
        var actMissing = () => missingCompanyCtx.CreateCompanyParameters();
        actMissing.Should().Throw<TenantNotFoundException>();

        var inconsistentCompanyCtx = Substitute.For<ICompanyContext>();
        inconsistentCompanyCtx.HasCompanyContext.Returns(true);
        inconsistentCompanyCtx.CompanyId.Returns((Guid?)null);
        var actInconsistent = () => inconsistentCompanyCtx.CreateCompanyParameters();
        actInconsistent.Should().Throw<TenantNotFoundException>();

        var bag = ctx.CreateCompanyParameters();
        bag.Get<Guid>("CompanyId").Should().Be(ValidCompanyGuid);
    }

    [Fact]
    public void WithMultiPlaneContext_SingleTenantHoldingAndBranchPermutations_BindsParametersAndFailsClosed()
    {
        DynamicParameters? nullParams = null;
        var holdingCtx = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(ValidTenantId, ValidCompanyGuid, branchId: ValidBranchGuid)
            .Build();

        var actNullParams = () => nullParams!.WithMultiPlaneContext(holdingCtx);
        actNullParams.Should().Throw<ArgumentNullException>().WithParameterName("parameters");

        var actNullCtx = () => new DynamicParameters().WithMultiPlaneContext(null!);
        actNullCtx.Should().Throw<ArgumentNullException>().WithParameterName("context");

        var controlCtx = new MultiPlaneContextBuilder().AsControlPlane().Build();
        var actNoTenant = () => controlCtx.CreateMultiPlaneParameters();
        actNoTenant.Should().Throw<TenantNotFoundException>();

        var emptyBranchCtx = new MultiPlaneContextBuilder()
            .AsTenantPlane(ValidTenantId)
            .WithBranchId(Guid.Empty)
            .Build();
        var actEmptyBranch = () => emptyBranchCtx.CreateMultiPlaneParameters(requireCompany: false);
        actEmptyBranch.Should().Throw<InvalidOperationException>().WithMessage("*EmptyIdentifierProhibited*");

        var tenantOnlyCtx = new MultiPlaneContextBuilder()
            .AsTenantPlane(ValidTenantId)
            .Build();
        var actRequireCompany = () => tenantOnlyCtx.CreateMultiPlaneParameters(requireCompany: true);
        actRequireCompany.Should().Throw<TenantNotFoundException>();

        var singleTenantBag = tenantOnlyCtx.CreateMultiPlaneParameters(requireCompany: false);
        singleTenantBag.Get<Guid>("TenantId").Should().Be(ValidTenantGuid);
        singleTenantBag.ParameterNames.Should().NotContain("CompanyId");
        singleTenantBag.ParameterNames.Should().NotContain("BranchId");

        var optionalHoldingBag = holdingCtx.CreateMultiPlaneParameters(requireCompany: false);
        optionalHoldingBag.Get<Guid>("TenantId").Should().Be(ValidTenantGuid);
        optionalHoldingBag.Get<Guid>("CompanyId").Should().Be(ValidCompanyGuid);
        optionalHoldingBag.Get<Guid>("BranchId").Should().Be(ValidBranchGuid);

        var requiredHoldingBag = holdingCtx.CreateMultiPlaneParameters(requireCompany: true);
        requiredHoldingBag.Get<Guid>("TenantId").Should().Be(ValidTenantGuid);
        requiredHoldingBag.Get<Guid>("CompanyId").Should().Be(ValidCompanyGuid);
        requiredHoldingBag.Get<Guid>("BranchId").Should().Be(ValidBranchGuid);
    }

    [Fact]
    public void WithMultiPlaneContext_BranchScopeAndCollapsedParameterCollisions_CoversAllGuardBranches()
    {
        // Custom IMultiPlaneContext that does NOT implement IBranchContext with a non-null BranchId
        var nonBranchCtx = Substitute.For<IMultiPlaneContext>();
        nonBranchCtx.Plane.Returns(ExecutionPlane.Tenant);
        nonBranchCtx.HasTenantContext.Returns(true);
        nonBranchCtx.TenantId.Returns(ValidTenantId);
        nonBranchCtx.HasCompanyContext.Returns(true);
        nonBranchCtx.CompanyId.Returns(ValidCompanyGuid);
        nonBranchCtx.BranchId.Returns(ValidBranchGuid);
        nonBranchCtx.IsAuthenticated.Returns(true);
        nonBranchCtx.UserId.Returns(Guid.Parse("44444444-4444-7000-8000-000000000004"));

        var nonBranchBag = new DynamicParameters().WithMultiPlaneContext(nonBranchCtx);
        nonBranchBag.Get<Guid>("BranchId").Should().Be(ValidBranchGuid);

        // IBranchContext with AllBranchesAllowed = false and AllowedBranchIds = null -> denied
        var nullAllowedCtx = Substitute.For<IMultiPlaneContext, IBranchContext>();
        nullAllowedCtx.Plane.Returns(ExecutionPlane.Tenant);
        nullAllowedCtx.HasTenantContext.Returns(true);
        nullAllowedCtx.TenantId.Returns(ValidTenantId);
        nullAllowedCtx.HasCompanyContext.Returns(true);
        nullAllowedCtx.CompanyId.Returns(ValidCompanyGuid);
        nullAllowedCtx.BranchId.Returns(ValidBranchGuid);
        nullAllowedCtx.IsAuthenticated.Returns(true);
        nullAllowedCtx.UserId.Returns(Guid.Parse("44444444-4444-7000-8000-000000000004"));
        ((IBranchContext)nullAllowedCtx).AllBranchesAllowed.Returns(false);
        ((IBranchContext)nullAllowedCtx).AllowedBranchIds.Returns((System.Collections.Generic.IReadOnlyList<Guid>?)null!);

        var actNullAllowed = () => new DynamicParameters().WithMultiPlaneContext(nullAllowedCtx);
        actNullAllowed.Should().Throw<InvalidOperationException>().WithMessage("*not authorized in AllowedBranchIds*");

        // CollapsedEquals trailing underscore & length-mismatch coverage in DapperParameterGuard
        var cleanCtx = new MultiPlaneContextBuilder().AsTenantPlane(ValidTenantId).Build();
        var bagWithDistinctPrefix = new DynamicParameters();
        bagWithDistinctPrefix.Add("tenant_id_extra_", 42);
        bagWithDistinctPrefix.Add("t_", 99);
        bagWithDistinctPrefix.WithMultiPlaneContext(cleanCtx);
        bagWithDistinctPrefix.Get<Guid>("TenantId").Should().Be(ValidTenantGuid);
    }
}
