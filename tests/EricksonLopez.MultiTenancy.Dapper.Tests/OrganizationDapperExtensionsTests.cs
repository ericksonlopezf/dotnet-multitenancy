// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Dapper;
using Xunit;

namespace EricksonLopez.MultiTenancy.Dapper.Tests;

public sealed class OrganizationDapperExtensionsTests
{
    private sealed class FakeOrgContext : IOrganizationContext
    {
        public ITenantInfo? Tenant { get; set; }
        public bool IsResolved => Tenant is not null && Tenant.Id.Value != Guid.Empty && Tenant.IsActive;
        public TenantResolutionSource Source => TenantResolutionSource.ExplicitScope;
        public Guid? CompanyId { get; set; }
        public Guid? BranchId { get; set; }
        public IReadOnlyList<Guid> AllowedBranchIds { get; set; } = [];
        public bool AllBranchesAllowed { get; set; }
    }

    [Fact]
    public void WithCompany_ShouldAddCompanyIdParameter()
    {
        var companyId = Guid.NewGuid();
        var context = new FakeOrgContext { CompanyId = companyId };
        var parameters = new DynamicParameters();

        parameters.WithCompany(context);

        parameters.Get<Guid>("CompanyId").Should().Be(companyId);
    }

    [Fact]
    public void WithBranch_ShouldAddBranchIdParameter()
    {
        var branchId = Guid.NewGuid();
        var context = new FakeOrgContext { BranchId = branchId, AllowedBranchIds = [branchId] };
        var parameters = new DynamicParameters();

        parameters.WithBranch(context);

        parameters.Get<Guid>("BranchId").Should().Be(branchId);
    }

    [Fact]
    public void WithOrganization_ShouldAddAllParameters()
    {
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var branchId = Guid.NewGuid();

        var context = new FakeOrgContext
        {
            Tenant = new TenantInfo(new TenantId(tenantId), "Test Tenant"),
            CompanyId = companyId,
            BranchId = branchId,
            AllowedBranchIds = [branchId]
        };

        var parameters = new DynamicParameters();
        parameters.WithOrganization(context);

        parameters.Get<Guid>("TenantId").Should().Be(tenantId);
        parameters.Get<Guid>("CompanyId").Should().Be(companyId);
        parameters.Get<Guid>("BranchId").Should().Be(branchId);
    }

    [Fact]
    public void WithCompany_EmptyOrNullCompanyId_DoesNotBindAndRejectsPrePopulatedCollision()
    {
        var emptyCtx = new FakeOrgContext { CompanyId = Guid.Empty };
        var parameters = new DynamicParameters();
        parameters.WithCompany(emptyCtx);
        parameters.ParameterNames.Should().NotContain("CompanyId");

        var nullCtx = new FakeOrgContext { CompanyId = null };
        parameters.WithCompany(nullCtx);
        parameters.ParameterNames.Should().NotContain("CompanyId");

        var poisoned = new DynamicParameters(new Dictionary<string, object?> { ["CompanyId"] = Guid.NewGuid() });
        var act = () => poisoned.WithCompany(nullCtx);
        act.Should().Throw<InvalidOperationException>();

        var poisonedSnake = new DynamicParameters(new Dictionary<string, object?> { ["company_id"] = Guid.NewGuid() });
        var actSnake = () => poisonedSnake.WithCompany(emptyCtx);
        actSnake.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void WithBranch_EmptyUnauthorizedAllBranchesAndAbsentBranch_EnforcesFailClosedRules()
    {
        var branchId = Guid.NewGuid();
        var otherBranchId = Guid.NewGuid();

        // AllBranchesAllowed = true allows any non-empty BranchId
        var allAllowedCtx = new FakeOrgContext { BranchId = branchId, AllBranchesAllowed = true };
        var bag = new DynamicParameters().WithBranch(allAllowedCtx);
        bag.Get<Guid>("BranchId").Should().Be(branchId);

        // Absent BranchId leaves bag empty when clean, rejects pre-populated BranchId / branch_id
        var absentCtx = new FakeOrgContext { BranchId = null };
        var cleanBag = new DynamicParameters().WithBranch(absentCtx);
        cleanBag.ParameterNames.Should().NotContain("BranchId");

        var poisonedBag = new DynamicParameters(new Dictionary<string, object?> { ["branch_id"] = otherBranchId });
        var actPoisoned = () => poisonedBag.WithBranch(absentCtx);
        actPoisoned.Should().Throw<InvalidOperationException>();

        // Empty Guid.Empty BranchId throws InvalidOperationException
        var emptyBranchCtx = new FakeOrgContext { BranchId = Guid.Empty, AllBranchesAllowed = true };
        var actEmpty = () => new DynamicParameters().WithBranch(emptyBranchCtx);
        actEmpty.Should().Throw<InvalidOperationException>();

        // Unauthorized BranchId (empty AllowedBranchIds or different AllowedBranchIds or null AllowedBranchIds) throws InvalidOperationException
        var unauthorizedCtx = new FakeOrgContext { BranchId = branchId, AllBranchesAllowed = false, AllowedBranchIds = [otherBranchId] };
        var actUnauth = () => new DynamicParameters().WithBranch(unauthorizedCtx);
        actUnauth.Should().Throw<InvalidOperationException>();

        var nullAllowedCtx = new FakeOrgContext { BranchId = branchId, AllBranchesAllowed = false, AllowedBranchIds = null! };
        var actNullAllowed = () => new DynamicParameters().WithBranch(nullAllowedCtx);
        actNullAllowed.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void WithOrganization_SingleTenantWithoutCompanyOrBranch_RejectsPrePopulatedSecondaryParameters()
    {
        var tenantId = Guid.NewGuid();
        var context = new FakeOrgContext
        {
            Tenant = new TenantInfo(new TenantId(tenantId), "SingleTenant"),
            CompanyId = null,
            BranchId = null
        };

        var clean = new DynamicParameters().WithOrganization(context);
        clean.Get<Guid>("TenantId").Should().Be(tenantId);
        clean.ParameterNames.Should().NotContain("CompanyId");
        clean.ParameterNames.Should().NotContain("BranchId");

        var poisonedCompany = new DynamicParameters(new Dictionary<string, object?> { ["companyId"] = Guid.NewGuid() });
        var actCompany = () => poisonedCompany.WithOrganization(context);
        actCompany.Should().Throw<InvalidOperationException>();

        var poisonedBranch = new DynamicParameters(new Dictionary<string, object?> { ["BranchId"] = Guid.NewGuid() });
        var actBranch = () => poisonedBranch.WithOrganization(context);
        actBranch.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("@@@")]
    [InlineData(":::")]
    [InlineData("???")]
    public void OrganizationHelpers_InvalidParameterNames_ThrowArgumentException(string invalidName)
    {
        var ctx = new FakeOrgContext
        {
            Tenant = new TenantInfo(TenantId.NewId(), "T"),
            CompanyId = Guid.NewGuid(),
            BranchId = Guid.NewGuid(),
            AllBranchesAllowed = true
        };

        var actCo = () => new DynamicParameters().WithCompany(ctx, invalidName);
        actCo.Should().Throw<ArgumentException>();

        var actBr = () => new DynamicParameters().WithBranch(ctx, invalidName);
        actBr.Should().Throw<ArgumentException>();

        var actOrg1 = () => new DynamicParameters().WithOrganization(ctx, tenantParam: invalidName);
        actOrg1.Should().Throw<ArgumentException>();

        var actOrg2 = () => new DynamicParameters().WithOrganization(ctx, companyParam: invalidName);
        actOrg2.Should().Throw<ArgumentException>();

        var actOrg3 = () => new DynamicParameters().WithOrganization(ctx, branchParam: invalidName);
        actOrg3.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void WithOrganization_WhenTenantUnresolved_ShouldThrowTenantNotFoundException()
    {
        var context = new FakeOrgContext
        {
            Tenant = null,
            CompanyId = Guid.NewGuid(),
            BranchId = Guid.NewGuid()
        };

        var parameters = new DynamicParameters();
        var act = () => parameters.WithOrganization(context);

        act.Should().Throw<TenantNotFoundException>();
    }

    [Fact]
    public void WithCompany_NullParameters_ThrowsArgumentNullException()
    {
        DynamicParameters parameters = null!;
        var context = new FakeOrgContext();
        var act = () => parameters.WithCompany(context);
        act.Should().Throw<ArgumentNullException>().WithParameterName("parameters");
    }

    [Fact]
    public void WithCompany_NullContext_ThrowsArgumentNullException()
    {
        var parameters = new DynamicParameters();
        var act = () => parameters.WithCompany(null!);
        act.Should().Throw<ArgumentNullException>().WithParameterName("companyContext");
    }

    [Fact]
    public void WithBranch_NullParameters_ThrowsArgumentNullException()
    {
        DynamicParameters parameters = null!;
        var context = new FakeOrgContext();
        var act = () => parameters.WithBranch(context);
        act.Should().Throw<ArgumentNullException>().WithParameterName("parameters");
    }

    [Fact]
    public void WithBranch_NullContext_ThrowsArgumentNullException()
    {
        var parameters = new DynamicParameters();
        var act = () => parameters.WithBranch(null!);
        act.Should().Throw<ArgumentNullException>().WithParameterName("branchContext");
    }

    [Fact]
    public void WithOrganization_NullParameters_ThrowsArgumentNullException()
    {
        DynamicParameters parameters = null!;
        var context = new FakeOrgContext();
        var act = () => parameters.WithOrganization(context);
        act.Should().Throw<ArgumentNullException>().WithParameterName("parameters");
    }

    [Fact]
    public void WithOrganization_NullContext_ThrowsArgumentNullException()
    {
        var parameters = new DynamicParameters();
        var act = () => parameters.WithOrganization(null!);
        act.Should().Throw<ArgumentNullException>().WithParameterName("context");
    }
}

