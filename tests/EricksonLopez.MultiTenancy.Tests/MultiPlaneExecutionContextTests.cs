// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MultiPlaneExecutionContextTests
{
    private static readonly Guid ValidTenantGuid = Guid.Parse("11111111-2222-7000-8000-000000000001");
    private static readonly TenantId ValidTenantId = new(ValidTenantGuid);
    private static readonly Guid ValidCompanyGuid = Guid.Parse("22222222-3333-7000-8000-000000000002");
    private static readonly Guid ValidBranchGuid = Guid.Parse("33333333-4444-7000-8000-000000000003");
    private static readonly Guid ValidUserGuid = Guid.Parse("44444444-5555-7000-8000-000000000004");
    private static readonly Guid ValidSpGuid = Guid.Parse("55555555-6666-7000-8000-000000000005");

    [Fact]
    public void Unauthenticated_EmptyWhitespaceAndValidCorrelation_NormalizesProperties()
    {
        var empty = MultiPlaneExecutionContext.Empty;
        empty.Plane.Should().Be(ExecutionPlane.Unspecified);
        empty.TenantId.IsEmpty.Should().BeTrue();
        empty.HasTenantContext.Should().BeFalse();
        empty.CompanyId.Should().BeNull();
        empty.OrganizationUnitId.Should().BeNull();
        empty.HasCompanyContext.Should().BeFalse();
        empty.HasOrganizationUnitContext.Should().BeFalse();
        empty.IsAuthenticated.Should().BeFalse();
        empty.IsBackgroundExecution.Should().BeFalse();

        MultiPlaneExecutionContext.Unauthenticated().Should().BeSameAs(MultiPlaneExecutionContext.Empty);
        MultiPlaneExecutionContext.Unauthenticated("   ").Should().BeSameAs(MultiPlaneExecutionContext.Empty);

        var traced = MultiPlaneExecutionContext.Unauthenticated("corr-123");
        traced.CorrelationId.Should().Be("corr-123");
        traced.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public void Constructor_EmptyAndPopulatedGuids_NormalizesAllFields()
    {
        var emptyFieldsCtx = new MultiPlaneExecutionContext(
            plane: ExecutionPlane.Tenant,
            tenantId: ValidTenantId,
            companyId: Guid.Empty,
            branchId: Guid.Empty,
            userId: Guid.Empty,
            servicePrincipalId: Guid.Empty,
            correlationId: "   ",
            isAuthenticated: true,
            isBackgroundExecution: false);

        emptyFieldsCtx.HasTenantContext.Should().BeTrue();
        emptyFieldsCtx.CompanyId.Should().BeNull();
        emptyFieldsCtx.OrganizationUnitId.Should().BeNull();
        emptyFieldsCtx.HasCompanyContext.Should().BeFalse();
        emptyFieldsCtx.HasOrganizationUnitContext.Should().BeFalse();
        emptyFieldsCtx.BranchId.Should().BeNull();
        emptyFieldsCtx.UserId.Should().BeNull();
        emptyFieldsCtx.ServicePrincipalId.Should().BeNull();
        emptyFieldsCtx.CorrelationId.Should().BeNull();

        var populatedSpCtx = new MultiPlaneExecutionContext(
            plane: ExecutionPlane.M2M,
            tenantId: ValidTenantId,
            companyId: ValidCompanyGuid,
            branchId: ValidBranchGuid,
            userId: ValidUserGuid,
            servicePrincipalId: ValidSpGuid,
            correlationId: "corr-456",
            isAuthenticated: true,
            isBackgroundExecution: true);

        populatedSpCtx.CompanyId.Should().Be(ValidCompanyGuid);
        populatedSpCtx.OrganizationUnitId.Should().Be(ValidCompanyGuid);
        populatedSpCtx.HasCompanyContext.Should().BeTrue();
        populatedSpCtx.HasOrganizationUnitContext.Should().BeTrue();
        populatedSpCtx.BranchId.Should().Be(ValidBranchGuid);
        populatedSpCtx.UserId.Should().Be(ValidUserGuid);
        populatedSpCtx.ServicePrincipalId.Should().Be(ValidSpGuid);
        populatedSpCtx.CorrelationId.Should().Be("corr-456");
    }

    [Fact]
    public void ForTenantAndForHoldingCompany_ForegroundAndBackgroundModes_EnforceGuardsAndCorrelation()
    {
        var actEmptyTenant = () => MultiPlaneExecutionContext.ForTenant(TenantId.Empty);
        actEmptyTenant.Should().Throw<ArgumentException>().WithParameterName("tenantId");

        var actHoldingEmptyTenant = () => MultiPlaneExecutionContext.ForHoldingCompany(TenantId.Empty, ValidCompanyGuid);
        actHoldingEmptyTenant.Should().Throw<ArgumentException>().WithParameterName("tenantId");

        var actHoldingEmptyCompany = () => MultiPlaneExecutionContext.ForHoldingCompany(ValidTenantId, Guid.Empty);
        actHoldingEmptyCompany.Should().Throw<ArgumentException>().WithParameterName("companyId");

        var foregroundTenant = MultiPlaneExecutionContext.ForTenant(
            ValidTenantId,
            userId: ValidUserGuid,
            isBackgroundExecution: false);
        foregroundTenant.CorrelationId.Should().BeNull();
        foregroundTenant.HasTenantContext.Should().BeTrue();
        foregroundTenant.HasCompanyContext.Should().BeFalse();

        var explicitCorrTenant = MultiPlaneExecutionContext.ForTenant(
            ValidTenantId,
            correlationId: "explicit-tenant-corr",
            isBackgroundExecution: true);
        explicitCorrTenant.CorrelationId.Should().Be("explicit-tenant-corr");

        var holding = MultiPlaneExecutionContext.ForHoldingCompany(
            ValidTenantId,
            ValidCompanyGuid,
            userId: ValidUserGuid,
            branchId: ValidBranchGuid,
            isBackgroundExecution: true);

        holding.Plane.Should().Be(ExecutionPlane.Tenant);
        holding.TenantId.Should().Be(ValidTenantId);
        holding.CompanyId.Should().Be(ValidCompanyGuid);
        holding.OrganizationUnitId.Should().Be(ValidCompanyGuid);
        holding.HasCompanyContext.Should().BeTrue();
        holding.HasOrganizationUnitContext.Should().BeTrue();
        holding.BranchId.Should().Be(ValidBranchGuid);
        holding.UserId.Should().Be(ValidUserGuid);
        holding.ServicePrincipalId.Should().BeNull();
        holding.IsBackgroundExecution.Should().BeTrue();
        holding.CorrelationId.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ForM2M_ForegroundBackgroundAndExplicitCorrelation_ForcesHumanUserNull()
    {
        var actEmptyTenant = () => MultiPlaneExecutionContext.ForM2M(TenantId.Empty, ValidSpGuid);
        actEmptyTenant.Should().Throw<ArgumentException>().WithParameterName("tenantId");

        var actEmptySp = () => MultiPlaneExecutionContext.ForM2M(ValidTenantId, Guid.Empty);
        actEmptySp.Should().Throw<ArgumentException>().WithParameterName("servicePrincipalId");

        var m2mExplicit = MultiPlaneExecutionContext.ForM2M(
            ValidTenantId,
            ValidSpGuid,
            companyId: ValidCompanyGuid,
            branchId: ValidBranchGuid,
            correlationId: "m2m-trace");

        m2mExplicit.Plane.Should().Be(ExecutionPlane.M2M);
        m2mExplicit.TenantId.Should().Be(ValidTenantId);
        m2mExplicit.ServicePrincipalId.Should().Be(ValidSpGuid);
        m2mExplicit.CompanyId.Should().Be(ValidCompanyGuid);
        m2mExplicit.BranchId.Should().Be(ValidBranchGuid);
        m2mExplicit.UserId.Should().BeNull();
        m2mExplicit.CorrelationId.Should().Be("m2m-trace");

        var m2mForeground = MultiPlaneExecutionContext.ForM2M(ValidTenantId, ValidSpGuid, isBackgroundExecution: false);
        m2mForeground.CorrelationId.Should().BeNull();

        var m2mBackground = MultiPlaneExecutionContext.ForM2M(ValidTenantId, ValidSpGuid, isBackgroundExecution: true);
        m2mBackground.CorrelationId.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ForControlPlaneAndForBootstrap_ForegroundAndBackgroundModes_IsolateFromTenantAndCompany()
    {
        var controlForeground = MultiPlaneExecutionContext.ForControlPlane(ValidUserGuid, isBackgroundExecution: false);
        controlForeground.CorrelationId.Should().BeNull();

        var controlExplicit = MultiPlaneExecutionContext.ForControlPlane(ValidUserGuid, correlationId: "ctrl-explicit");
        controlExplicit.CorrelationId.Should().Be("ctrl-explicit");

        var controlBackground = MultiPlaneExecutionContext.ForControlPlane(ValidUserGuid, isBackgroundExecution: true);
        controlBackground.Plane.Should().Be(ExecutionPlane.Control);
        controlBackground.TenantId.IsEmpty.Should().BeTrue();
        controlBackground.CompanyId.Should().BeNull();
        controlBackground.UserId.Should().Be(ValidUserGuid);
        controlBackground.CorrelationId.Should().NotBeNullOrWhiteSpace();

        var bootstrapDefault = MultiPlaneExecutionContext.ForBootstrap();
        bootstrapDefault.Plane.Should().Be(ExecutionPlane.Bootstrap);
        bootstrapDefault.TenantId.IsEmpty.Should().BeTrue();
        bootstrapDefault.CompanyId.Should().BeNull();
        bootstrapDefault.IsAuthenticated.Should().BeFalse();
        bootstrapDefault.IsBackgroundExecution.Should().BeTrue();
        bootstrapDefault.CorrelationId.Should().NotBeNullOrWhiteSpace();

        var bootstrapExplicit = MultiPlaneExecutionContext.ForBootstrap("boot-corr-1");
        bootstrapExplicit.CorrelationId.Should().Be("boot-corr-1");
    }

    [Fact]
    public async Task AmbientMultiPlaneContextAccessor_NestedScopesFallbackAndConcurrency_IsolateCleanly()
    {
        var nullReturningFallbackAccessor = new AmbientMultiPlaneContextAccessor(() => null!);
        nullReturningFallbackAccessor.Current.Should().BeSameAs(MultiPlaneExecutionContext.Empty);

        var accessor = new AmbientMultiPlaneContextAccessor();
        accessor.Current.Should().BeSameAs(MultiPlaneExecutionContext.Empty);

        var actNull = () => accessor.BeginScope(null!);
        actNull.Should().Throw<ArgumentNullException>().WithParameterName("context");

        var outerCtx = MultiPlaneExecutionContext.ForControlPlane(ValidUserGuid);
        var innerCtx = MultiPlaneExecutionContext.ForHoldingCompany(ValidTenantId, ValidCompanyGuid);

        using (var outerScope = accessor.BeginScope(outerCtx))
        {
            accessor.Current.Should().BeSameAs(outerCtx);

            using (var innerScope = accessor.BeginScope(innerCtx))
            {
                accessor.Current.Should().BeSameAs(innerCtx);
                innerScope.Dispose();
                innerScope.Dispose();
                accessor.Current.Should().BeSameAs(outerCtx);
            }

            outerScope.Dispose();
            accessor.Current.Should().BeSameAs(MultiPlaneExecutionContext.Empty);
        }

        var t1Id = TenantId.NewId();
        var t2Id = TenantId.NewId();

        var task1 = Task.Run(async () =>
        {
            using var _ = accessor.BeginScope(MultiPlaneExecutionContext.ForTenant(t1Id));
            await Task.Yield();
            return accessor.Current.TenantId;
        });

        var task2 = Task.Run(async () =>
        {
            using var _ = accessor.BeginScope(MultiPlaneExecutionContext.ForTenant(t2Id));
            await Task.Yield();
            return accessor.Current.TenantId;
        });

        var results = await Task.WhenAll(task1, task2);
        results[0].Should().Be(t1Id);
        results[1].Should().Be(t2Id);
    }

    [Fact]
    public void AddMultiPlaneExecutionContext_DefaultAndFallbackResolvers_RegisterScopedServices()
    {
        IServiceCollection? nullServices = null;
        var actNull = () => nullServices!.AddMultiPlaneExecutionContext();
        actNull.Should().Throw<ArgumentNullException>();

        var services1 = new ServiceCollection();
        services1.AddMultiPlaneExecutionContext();
        using var sp1 = services1.BuildServiceProvider();
        using (var scope = sp1.CreateScope())
        {
            var accessor = scope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>();
            var current = scope.ServiceProvider.GetRequiredService<IMultiPlaneContext>();
            current.Should().BeSameAs(MultiPlaneExecutionContext.Empty);
            accessor.Should().NotBeNull();
        }

        var fallbackCtx = MultiPlaneExecutionContext.ForControlPlane(ValidUserGuid);
        var services2 = new ServiceCollection();
        services2.AddMultiPlaneExecutionContext(_ => fallbackCtx);
        using var sp2 = services2.BuildServiceProvider();
        using (var scope = sp2.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IMultiPlaneContext>().Should().BeSameAs(fallbackCtx);
        }
    }
}
