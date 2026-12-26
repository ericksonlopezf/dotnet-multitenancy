// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Dapper;
using EricksonLopez.MultiTenancy.Dapper;
using EricksonLopez.MultiTenancy.Testing;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MtAdvDapperRedGreenTests
{
    [Theory]
    [InlineData("tenantId")]
    [InlineData("TENANTID")]
    [InlineData("tenant_id")]
    [InlineData("TENANT_ID")]
    [InlineData("__tenant__id__")]
    public void MT_ADV_032_WithTenant_RejectsCaseVariantAndSnakeCaseCollisionsFailClosed(string collidingKey)
    {
        var tenantA = TenantId.NewId();
        var attackerTenantB = TenantId.NewId();
        var ctx = new TenantContextBuilder().WithId(tenantA).WithName("acme").BuildContext();

        var untrustedDict = new Dictionary<string, object?>
        {
            ["Id"] = 42,
            [collidingKey] = attackerTenantB.Value
        };

        var dp = new DynamicParameters(untrustedDict);

        var act = () => dp.WithTenant(ctx);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void MT_ADV_032_WithTenant_ExactOrdinalMatch_OverwritesAttackerValueInPlaceAndAllowsPrefixSigil()
    {
        var tenantA = TenantId.NewId();
        var attackerTenantB = TenantId.NewId();
        var ctx = new TenantContextBuilder().WithId(tenantA).WithName("acme").BuildContext();

        var untrustedDict = new Dictionary<string, object?>
        {
            ["Id"] = 42,
            ["TenantId"] = attackerTenantB.Value
        };

        var dp = new DynamicParameters(untrustedDict);
        dp.WithTenant(ctx, "@TenantId");

        dp.Get<Guid>("TenantId").Should().Be(tenantA.Value);
        dp.Get<int>("Id").Should().Be(42);
    }

    [Fact]
    public void MT_ADV_032_WithTenant_CombinedExactAndCaseVariantDictionary_ThrowsInvalidOperationException()
    {
        var tenantA = TenantId.NewId();
        var attackerTenantB = TenantId.NewId();
        var ctx = new TenantContextBuilder().WithId(tenantA).WithName("acme").BuildContext();

        var untrustedDict = new Dictionary<string, object?>
        {
            ["TenantId"] = attackerTenantB.Value,
            ["tenantId"] = attackerTenantB.Value
        };

        var dp = new DynamicParameters(untrustedDict);
        var act = () => dp.WithTenant(ctx);
        act.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("@")]
    [InlineData(":?@")]
    public void MT_ADV_032_TenantAndMultiPlaneHelpers_NullOrWhitespaceParameterName_ThrowsArgumentException(string? invalidName)
    {
        var tenantA = TenantId.NewId();
        var ctx = new TenantContextBuilder().WithId(tenantA).WithName("acme").BuildContext();
        var mpCtx = new MultiPlaneContextBuilder().AsHoldingCompanyPlane(tenantA, Guid.NewGuid()).Build();

        var actWithTenant = () => new DynamicParameters().WithTenant(ctx, invalidName!);
        actWithTenant.Should().Throw<ArgumentException>();

        var actCreateTenant = () => ctx.CreateTenantParameters(invalidName!);
        actCreateTenant.Should().Throw<ArgumentException>();

        var actReqCompany = () => new DynamicParameters().WithRequiredCompany(mpCtx, invalidName!);
        actReqCompany.Should().Throw<ArgumentException>();

        var actCreateCompany = () => mpCtx.CreateCompanyParameters(invalidName!);
        actCreateCompany.Should().Throw<ArgumentException>();

        var actMp = () => new DynamicParameters().WithMultiPlaneContext(mpCtx, tenantParam: invalidName!);
        actMp.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void MT_ADV_032_WithMultiPlaneContext_RejectsUnspecifiedContaminatedAndPrePopulatedParameters()
    {
        var tenantA = TenantId.NewId();
        var spGuid = Guid.NewGuid();
        var userGuid = Guid.NewGuid();

        // Unspecified plane even with TenantId must fail closed
        var unspecifiedCtx = Substitute.For<IMultiPlaneContext>();
        unspecifiedCtx.Plane.Returns(ExecutionPlane.Unspecified);
        unspecifiedCtx.TenantId.Returns(tenantA);
        unspecifiedCtx.HasTenantContext.Returns(true);

        var actUnspecified = () => new DynamicParameters().WithMultiPlaneContext(unspecifiedCtx);
        actUnspecified.Should().Throw<InvalidOperationException>();

        // M2M plane contaminated with human UserId must fail closed
        var contaminatedM2m = Substitute.For<IMultiPlaneContext>();
        contaminatedM2m.Plane.Returns(ExecutionPlane.M2M);
        contaminatedM2m.TenantId.Returns(tenantA);
        contaminatedM2m.HasTenantContext.Returns(true);
        contaminatedM2m.ServicePrincipalId.Returns(spGuid);
        contaminatedM2m.UserId.Returns(userGuid);

        var actContaminatedM2m = () => new DynamicParameters().WithMultiPlaneContext(contaminatedM2m);
        actContaminatedM2m.Should().Throw<InvalidOperationException>();

        // Tenant plane contaminated with ServicePrincipalId must fail closed
        var contaminatedTenant = Substitute.For<IMultiPlaneContext>();
        contaminatedTenant.Plane.Returns(ExecutionPlane.Tenant);
        contaminatedTenant.TenantId.Returns(tenantA);
        contaminatedTenant.HasTenantContext.Returns(true);
        contaminatedTenant.ServicePrincipalId.Returns(spGuid);

        var actContaminatedTenant = () => new DynamicParameters().WithMultiPlaneContext(contaminatedTenant);
        actContaminatedTenant.Should().Throw<InvalidOperationException>();

        // Tenant plane missing TenantId throws TenantNotFoundException
        var missingTenant = Substitute.For<IMultiPlaneContext>();
        missingTenant.Plane.Returns(ExecutionPlane.Tenant);
        missingTenant.TenantId.Returns(TenantId.Empty);

        var actMissingTenant = () => new DynamicParameters().WithMultiPlaneContext(missingTenant);
        actMissingTenant.Should().Throw<TenantNotFoundException>();

        // Valid M2M plane succeeds
        var validM2m = new MultiPlaneContextBuilder().AsM2MPlane(tenantA, spGuid).Build();
        var m2mBag = validM2m.CreateMultiPlaneParameters();
        m2mBag.Get<Guid>("TenantId").Should().Be(tenantA.Value);

        // Pre-populated CompanyId or BranchId when absent throws InvalidOperationException
        var poisonedCompany = new DynamicParameters(new Dictionary<string, object?> { ["CompanyId"] = Guid.NewGuid() });
        var actPoisonedCo = () => poisonedCompany.WithMultiPlaneContext(validM2m);
        actPoisonedCo.Should().Throw<InvalidOperationException>();

        var poisonedBranch = new DynamicParameters(new Dictionary<string, object?> { ["branch_id"] = Guid.NewGuid() });
        var actPoisonedBr = () => poisonedBranch.WithMultiPlaneContext(validM2m);
        actPoisonedBr.Should().Throw<InvalidOperationException>();

        // Null context on CreateMultiPlaneParameters throws ArgumentNullException
        IMultiPlaneContext nullMp = null!;
        var actNullCreate = () => nullMp.CreateMultiPlaneParameters();
        actNullCreate.Should().Throw<ArgumentNullException>();

        // Empty Guid.Empty CompanyId on WithRequiredCompany fails closed
        var emptyCompanySub = Substitute.For<ICompanyContext>();
        emptyCompanySub.HasCompanyContext.Returns(true);
        emptyCompanySub.CompanyId.Returns(Guid.Empty);
        var actEmptyCompany = () => new DynamicParameters().WithRequiredCompany(emptyCompanySub);
        actEmptyCompany.Should().Throw<TenantNotFoundException>();

        // IMultiPlaneContext that also implements IBranchContext checks AllowedBranchIds
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();
        var hybridUnauth = new HybridMultiPlaneBranchContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = tenantA,
            BranchId = branchA,
            AllBranchesAllowed = false,
            AllowedBranchIds = [branchB]
        };
        var actHybridUnauth = () => new DynamicParameters().WithMultiPlaneContext(hybridUnauth);
        actHybridUnauth.Should().Throw<InvalidOperationException>();

        var hybridAuth = new HybridMultiPlaneBranchContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = tenantA,
            CompanyId = Guid.NewGuid(),
            BranchId = branchA,
            AllBranchesAllowed = false,
            AllowedBranchIds = [branchA]
        };
        var hybridBag = new DynamicParameters().WithMultiPlaneContext(hybridAuth);
        hybridBag.Get<Guid>("BranchId").Should().Be(branchA);
    }

    [Fact]
    public void MT_ADV_032_MutationHardening_ReservedSnakeAliases_RightHandUnderscores_NullGuards_And_ExactMessages()
    {
        var tenantGuid = Guid.NewGuid();
        var tenantId = new TenantId(tenantGuid);
        var companyGuid = Guid.NewGuid();
        var branchGuid = Guid.NewGuid();
        var spGuid = Guid.NewGuid();
        var tenantCtx = new TenantContextBuilder().WithId(tenantId).WithName("acme").BuildContext();

        // 1. Null-context checks fire BEFORE parameterName validation (kills ThrowIfNull statement removal on Create* methods)
        Assert.Throws<ArgumentNullException>(() => ((ITenantContext)null!).CreateTenantParameters(""));
        Assert.Throws<ArgumentNullException>(() => ((ICompanyContext)null!).CreateCompanyParameters(""));
        Assert.Throws<ArgumentNullException>(() => ((IMultiPlaneContext)null!).CreateMultiPlaneParameters(tenantParam: ""));

        // 2. Prefix-only parameter name exact message check
        var prefixEx = Assert.Throws<ArgumentException>(() => new DynamicParameters().WithTenant(tenantCtx, "@@@"));
        prefixEx.Message.Should().Contain("at least one identifier character");
        prefixEx.ParamName.Should().Be("parameterName");

        // 3. CollapsedEquals right-hand underscore loop (cleanParamName contains underscores)
        var dpWithCamel = new DynamicParameters(new Dictionary<string, object?> { ["TenantId"] = Guid.NewGuid() });
        var rightUnderscoreEx = Assert.Throws<InvalidOperationException>(() => dpWithCamel.WithTenant(tenantCtx, "@__tenant__id__"));
        rightUnderscoreEx.Message.Should().Contain("existing parameter 'TenantId' conflicts with security context parameter '__tenant__id__'");

        var dpCleanForUnderscore = new DynamicParameters(new Dictionary<string, object?> { ["Other"] = 1 });
        dpCleanForUnderscore.WithTenant(tenantCtx, "@__custom_tid__");
        dpCleanForUnderscore.Get<Guid>("__custom_tid__").Should().Be(tenantGuid);

        // 4. Reserved snake_case aliases ("tenant_id", "company_id", "branch_id") MUST be blocked even when caller uses custom parameter names!
        var dpSnakeTenant = new DynamicParameters(new Dictionary<string, object?> { ["tenant_id"] = Guid.NewGuid() });
        Assert.Throws<InvalidOperationException>(() => dpSnakeTenant.WithTenant(tenantCtx, "@Tid"))
            .Message.Should().Contain("conflicts with security context parameter 'Tid'");

        var orgFull = new StubOrganizationContext
        {
            Tenant = new TenantInfo(tenantId, "acme"),
            CompanyId = companyGuid,
            HasCompanyOverride = true,
            BranchId = branchGuid,
            AllBranchesAllowed = true
        };

        var dpSnakeOrg1 = new DynamicParameters(new Dictionary<string, object?> { ["tenant_id"] = Guid.NewGuid() });
        Assert.Throws<InvalidOperationException>(() => dpSnakeOrg1.WithOrganization(orgFull, "@Tid", "@Cid", "@Bid"));

        var dpSnakeOrg2 = new DynamicParameters(new Dictionary<string, object?> { ["company_id"] = Guid.NewGuid() });
        Assert.Throws<InvalidOperationException>(() => dpSnakeOrg2.WithCompany(orgFull, "@Cid"));
        Assert.Throws<InvalidOperationException>(() => new DynamicParameters(new Dictionary<string, object?> { ["company_id"] = Guid.NewGuid() }).WithOrganization(orgFull, "@Tid", "@Cid", "@Bid"));

        var dpSnakeOrg3 = new DynamicParameters(new Dictionary<string, object?> { ["branch_id"] = Guid.NewGuid() });
        Assert.Throws<InvalidOperationException>(() => dpSnakeOrg3.WithBranch(orgFull, "@Bid"));
        Assert.Throws<InvalidOperationException>(() => new DynamicParameters(new Dictionary<string, object?> { ["branch_id"] = Guid.NewGuid() }).WithOrganization(orgFull, "@Tid", "@Cid", "@Bid"));

        // Absent company/branch with pre-populated snake_case alias and custom parameter names + exact message
        var orgMinimal = new StubOrganizationContext
        {
            Tenant = new TenantInfo(tenantId, "acme"),
            CompanyId = null,
            HasCompanyOverride = false,
            BranchId = null
        };
        Assert.Throws<InvalidOperationException>(() =>
                new DynamicParameters(new Dictionary<string, object?> { ["company_id"] = Guid.NewGuid() }).WithCompany(orgMinimal, "@Cid"))
            .Message.Should().Contain("cannot be pre-populated when 'Cid' is absent");
        Assert.Throws<InvalidOperationException>(() =>
            new DynamicParameters(new Dictionary<string, object?> { ["company_id"] = Guid.NewGuid() }).WithOrganization(orgMinimal, "@Tid", "@Cid", "@Bid"));
        Assert.Throws<InvalidOperationException>(() =>
            new DynamicParameters(new Dictionary<string, object?> { ["branch_id"] = Guid.NewGuid() }).WithBranch(orgMinimal, "@Bid"));
        Assert.Throws<InvalidOperationException>(() =>
            new DynamicParameters(new Dictionary<string, object?> { ["branch_id"] = Guid.NewGuid() }).WithOrganization(orgMinimal, "@Tid", "@Cid", "@Bid"));

        // HasCompanyContext = false even when CompanyId has a Guid -> must NOT add CompanyId (kills && -> || mutant)
        var inconsistentCompany = new StubOrganizationContext
        {
            Tenant = new TenantInfo(tenantId, "acme"),
            CompanyId = companyGuid,
            HasCompanyOverride = false
        };
        var bagInconsistent1 = new DynamicParameters().WithCompany(inconsistentCompany);
        bagInconsistent1.ParameterNames.Should().NotContain("CompanyId");
        var bagInconsistent2 = new DynamicParameters().WithOrganization(inconsistentCompany);
        bagInconsistent2.ParameterNames.Should().NotContain("CompanyId");

        // Exact messages on OrganizationDapperExtensions BranchId == Guid.Empty & unauthorized branch
        var emptyBranchOrg = new StubOrganizationContext
        {
            Tenant = new TenantInfo(tenantId, "acme"),
            BranchId = Guid.Empty
        };
        Assert.Throws<InvalidOperationException>(() => new DynamicParameters().WithBranch(emptyBranchOrg))
            .Message.Should().Be("BranchId cannot be Guid.Empty when specified in the branch context.");

        var unauthBranchOrg = new StubOrganizationContext
        {
            Tenant = new TenantInfo(tenantId, "acme"),
            BranchId = branchGuid,
            AllBranchesAllowed = false,
            AllowedBranchIds = []
        };
        Assert.Throws<InvalidOperationException>(() => new DynamicParameters().WithBranch(unauthBranchOrg))
            .Message.Should().Be($"Branch '{branchGuid}' is not authorized in AllowedBranchIds for the current execution context.");

        // 5. MultiPlaneDapperExtensions exact messages, M2M requireCompany validation, and custom param snake_case collisions
        Assert.Throws<TenantNotFoundException>(() => new DynamicParameters().WithRequiredCompany(orgMinimal))
            .Message.Should().Be("Holding isolation requires a resolved non-empty CompanyId in the active execution context.");

        Assert.Throws<InvalidOperationException>(() =>
            new DynamicParameters(new Dictionary<string, object?> { ["company_id"] = Guid.NewGuid() }).WithRequiredCompany(orgFull, "@Cid"));

        var m2mNoCompany = new MultiPlaneContextBuilder().AsM2MPlane(tenantId, spGuid).Build();
        Assert.Throws<TenantNotFoundException>(() => m2mNoCompany.CreateMultiPlaneParameters(requireCompany: true))
            .Message.Should().NotBeNullOrWhiteSpace();

        var controlCtx = new MultiPlaneContextBuilder().AsControlPlane().Build();
        Assert.Throws<TenantNotFoundException>(() => controlCtx.CreateMultiPlaneParameters())
            .Message.Should().Be("Multi-plane Dapper query parameterization requires a non-empty TenantId in the active execution context.");

        var mpFull = new MultiPlaneContextBuilder().AsHoldingCompanyPlane(tenantId, companyGuid, branchId: branchGuid).Build();
        Assert.Throws<InvalidOperationException>(() =>
            new DynamicParameters(new Dictionary<string, object?> { ["tenant_id"] = Guid.NewGuid() }).WithMultiPlaneContext(mpFull, tenantParam: "@Tid", companyParam: "@Cid", branchParam: "@Bid"));
        Assert.Throws<InvalidOperationException>(() =>
            new DynamicParameters(new Dictionary<string, object?> { ["company_id"] = Guid.NewGuid() }).WithMultiPlaneContext(mpFull, tenantParam: "@Tid", companyParam: "@Cid", branchParam: "@Bid"));
        Assert.Throws<InvalidOperationException>(() =>
            new DynamicParameters(new Dictionary<string, object?> { ["branch_id"] = Guid.NewGuid() }).WithMultiPlaneContext(mpFull, tenantParam: "@Tid", companyParam: "@Cid", branchParam: "@Bid"));

        Assert.Throws<InvalidOperationException>(() =>
            new DynamicParameters(new Dictionary<string, object?> { ["company_id"] = Guid.NewGuid() }).WithMultiPlaneContext(m2mNoCompany, tenantParam: "@Tid", companyParam: "@Cid", branchParam: "@Bid"));
        Assert.Throws<InvalidOperationException>(() =>
            new DynamicParameters(new Dictionary<string, object?> { ["branch_id"] = Guid.NewGuid() }).WithMultiPlaneContext(m2mNoCompany, tenantParam: "@Tid", companyParam: "@Cid", branchParam: "@Bid"));
    }

    private sealed class StubOrganizationContext : IOrganizationContext
    {
        public ITenantInfo? Tenant { get; init; }
        public bool IsResolved => Tenant is not null && !Tenant.Id.IsEmpty && Tenant.IsActive;
        public TenantResolutionSource Source => TenantResolutionSource.ExplicitScope;
        public Guid? CompanyId { get; init; }
        public bool HasCompanyOverride { get; init; }
        bool ICompanyContext.HasCompanyContext => HasCompanyOverride;
        public Guid? BranchId { get; init; }
        public IReadOnlyList<Guid> AllowedBranchIds { get; init; } = [];
        public bool AllBranchesAllowed { get; init; }
    }

    private sealed class HybridMultiPlaneBranchContext : IMultiPlaneContext, IBranchContext
    {
        public ExecutionPlane Plane { get; init; }
        public TenantId TenantId { get; init; }
        public Guid? CompanyId { get; init; }
        public Guid? BranchId { get; init; }
        public Guid? UserId { get; init; }
        public Guid? ServicePrincipalId { get; init; }
        public string? CorrelationId { get; init; }
        public bool IsAuthenticated => true;
        public bool IsBackgroundExecution => false;
        public IReadOnlyList<Guid> AllowedBranchIds { get; init; } = [];
        public bool AllBranchesAllowed { get; init; }
    }
}
