// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.MultiTenancy.Abstractions.Tests;

public sealed class MultiPlaneAbstractionsTests
{
    private static readonly Guid ValidTenantGuid = Guid.Parse("11111111-1111-7000-8000-000000000001");
    private static readonly Guid ValidCompanyGuid = Guid.Parse("22222222-2222-7000-8000-000000000002");
    private static readonly Guid ValidUserGuid = Guid.Parse("33333333-3333-7000-8000-000000000003");
    private static readonly Guid ValidSpGuid = Guid.Parse("44444444-4444-7000-8000-000000000004");

    [Theory]
    [InlineData(ExecutionPlane.Unspecified, "")]
    [InlineData(ExecutionPlane.Control, "CONTROL")]
    [InlineData(ExecutionPlane.Tenant, "TENANT")]
    [InlineData(ExecutionPlane.M2M, "M2M")]
    [InlineData(ExecutionPlane.Bootstrap, "BOOTSTRAP")]
    public void ToWireCode_DefinedPlane_ReturnsExpectedUppercaseWireCode(ExecutionPlane plane, string expected)
    {
        plane.ToWireCode().Should().Be(expected);
    }

    [Fact]
    public void ToWireCode_UndefinedEnumValue_ThrowsArgumentOutOfRangeException()
    {
        var invalid = (ExecutionPlane)99;
        var act = () => invalid.ToWireCode();
        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("plane");
    }

    [Theory]
    [InlineData("CONTROL", ExecutionPlane.Control)]
    [InlineData(" control ", ExecutionPlane.Control)]
    [InlineData("TENANT", ExecutionPlane.Tenant)]
    [InlineData("tenant", ExecutionPlane.Tenant)]
    [InlineData("M2M", ExecutionPlane.M2M)]
    [InlineData("m2m", ExecutionPlane.M2M)]
    [InlineData("SERVICE", ExecutionPlane.M2M)]
    [InlineData("service", ExecutionPlane.M2M)]
    [InlineData("BOOTSTRAP", ExecutionPlane.Bootstrap)]
    [InlineData(" bootstrap ", ExecutionPlane.Bootstrap)]
    public void TryParseWireCode_ValidStringAndSpan_ReturnsTrueAndExpectedPlane(string raw, ExecutionPlane expected)
    {
        ExecutionPlaneExtensions.TryParseWireCode(raw, out var fromString).Should().BeTrue();
        fromString.Should().Be(expected);

        ExecutionPlaneExtensions.TryParseWireCode(raw.AsSpan(), out var fromSpan).Should().BeTrue();
        fromSpan.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("UNKNOWN")]
    [InlineData("SUPERADMIN")]
    public void TryParseWireCode_InvalidOrWhitespace_ReturnsFalseAndUnspecified(string? raw)
    {
        ExecutionPlaneExtensions.TryParseWireCode(raw, out var fromString).Should().BeFalse();
        fromString.Should().Be(ExecutionPlane.Unspecified);

        if (raw is not null)
        {
            ExecutionPlaneExtensions.TryParseWireCode(raw.AsSpan(), out var fromSpan).Should().BeFalse();
            fromSpan.Should().Be(ExecutionPlane.Unspecified);
        }
    }

    [Fact]
    public void IMultiPlaneContext_DefaultMembers_MirrorTenantAndCompanyState()
    {
        IMultiPlaneContext populated = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = new TenantId(ValidTenantGuid),
            CompanyId = ValidCompanyGuid
        };

        populated.HasTenantContext.Should().BeTrue();
        populated.OrganizationUnitId.Should().Be(ValidCompanyGuid);
        populated.HasOrganizationUnitContext.Should().BeTrue();

        IMultiPlaneContext empty = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.Control,
            TenantId = TenantId.Empty,
            CompanyId = Guid.Empty
        };

        empty.HasTenantContext.Should().BeFalse();
        empty.OrganizationUnitId.Should().Be(Guid.Empty);
        empty.HasOrganizationUnitContext.Should().BeFalse();
    }

    [Fact]
    public void Validate_NullContext_ThrowsArgumentNullException()
    {
        var act = () => MultiPlaneContextValidator.Validate(null!);
        act.Should().Throw<ArgumentNullException>().WithParameterName("context");
    }

    [Fact]
    public void Validate_UnspecifiedPlane_ReturnsUnspecifiedPlaneError()
    {
        var ctx = new StubMultiPlaneContext { Plane = ExecutionPlane.Unspecified };
        var result = MultiPlaneContextValidator.Validate(ctx);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MultiPlaneErrors.UnspecifiedPlane.Code);
    }

    [Fact]
    public void Validate_CleanControlPlane_Succeeds()
    {
        var ctx = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.Control,
            UserId = ValidUserGuid,
            IsAuthenticated = true
        };

        MultiPlaneContextValidator.Validate(ctx).IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Validate_ContaminatedControlPlane_ReturnsControlPlaneContaminatedError(
        bool hasTenant,
        bool hasCompany,
        bool hasServicePrincipal)
    {
        var ctx = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.Control,
            TenantId = hasTenant ? new TenantId(ValidTenantGuid) : TenantId.Empty,
            CompanyId = hasCompany ? ValidCompanyGuid : null,
            ServicePrincipalId = hasServicePrincipal ? ValidSpGuid : null
        };

        var result = MultiPlaneContextValidator.Validate(ctx);
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MultiPlaneErrors.ControlPlaneContaminated.Code);
    }

    [Fact]
    public void Validate_BootstrapPlaneBackgroundAndClean_Succeeds()
    {
        var ctx = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.Bootstrap,
            IsBackgroundExecution = true
        };

        MultiPlaneContextValidator.Validate(ctx).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Validate_BootstrapPlaneForegroundExecution_ReturnsBootstrapNetworkProhibited()
    {
        var ctx = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.Bootstrap,
            IsBackgroundExecution = false
        };

        var result = MultiPlaneContextValidator.Validate(ctx);
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MultiPlaneErrors.BootstrapNetworkProhibited.Code);

        var relaxed = new MultiPlaneValidationOptions { RequireBackgroundForBootstrapPlane = false };
        MultiPlaneContextValidator.Validate(ctx, relaxed).IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Validate_BootstrapPlaneContaminated_ReturnsBootstrapPlaneContaminated(
        bool hasTenant,
        bool hasCompany,
        bool hasSp)
    {
        var ctx = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.Bootstrap,
            IsBackgroundExecution = true,
            TenantId = hasTenant ? new TenantId(ValidTenantGuid) : TenantId.Empty,
            CompanyId = hasCompany ? ValidCompanyGuid : null,
            ServicePrincipalId = hasSp ? ValidSpGuid : null
        };

        var result = MultiPlaneContextValidator.Validate(ctx);
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MultiPlaneErrors.BootstrapPlaneContaminated.Code);
    }

    [Fact]
    public void Validate_TenantPlaneSingleAndHoldingModes_EnforcesExpectedInvariants()
    {
        var singleTenant = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = new TenantId(ValidTenantGuid),
            UserId = ValidUserGuid
        };

        MultiPlaneContextValidator.Validate(singleTenant).IsSuccess.Should().BeTrue();

        var holdingRequired = new MultiPlaneValidationOptions { RequireCompanyInTenantPlane = true };
        var missingCompanyResult = MultiPlaneContextValidator.Validate(singleTenant, holdingRequired);
        missingCompanyResult.IsFailure.Should().BeTrue();
        missingCompanyResult.Error.Code.Should().Be(MultiPlaneErrors.CompanyContextMissing.Code);

        var validHolding = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = new TenantId(ValidTenantGuid),
            CompanyId = ValidCompanyGuid,
            UserId = ValidUserGuid
        };
        MultiPlaneContextValidator.Validate(validHolding, holdingRequired).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Validate_TenantPlaneMissingTenantOrWithServicePrincipal_FailsClosed()
    {
        var missingTenant = new StubMultiPlaneContext { Plane = ExecutionPlane.Tenant };
        MultiPlaneContextValidator.Validate(missingTenant).Error.Code
            .Should().Be(MultiPlaneErrors.TenantContextMissing.Code);

        var withSp = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = new TenantId(ValidTenantGuid),
            ServicePrincipalId = ValidSpGuid
        };
        MultiPlaneContextValidator.Validate(withSp).Error.Code
            .Should().Be(MultiPlaneErrors.TenantPlaneServicePrincipalProhibited.Code);
    }

    [Fact]
    public void Validate_M2MPlaneValidAndAdversarialPermutations_EnforcesStrictSeparation()
    {
        var validM2M = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = new TenantId(ValidTenantGuid),
            ServicePrincipalId = ValidSpGuid
        };
        MultiPlaneContextValidator.Validate(validM2M).IsSuccess.Should().BeTrue();

        var holdingOpts = new MultiPlaneValidationOptions { RequireCompanyInM2MPlane = true };
        MultiPlaneContextValidator.Validate(validM2M, holdingOpts).Error.Code
            .Should().Be(MultiPlaneErrors.CompanyContextMissing.Code);

        var validHoldingM2M = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = new TenantId(ValidTenantGuid),
            CompanyId = ValidCompanyGuid,
            ServicePrincipalId = ValidSpGuid
        };
        MultiPlaneContextValidator.Validate(validHoldingM2M, holdingOpts).IsSuccess.Should().BeTrue();

        var missingSp = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = new TenantId(ValidTenantGuid)
        };
        MultiPlaneContextValidator.Validate(missingSp).Error.Code
            .Should().Be(MultiPlaneErrors.M2MContextIncomplete.Code);

        var withHumanUser = new StubMultiPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = new TenantId(ValidTenantGuid),
            ServicePrincipalId = ValidSpGuid,
            UserId = ValidUserGuid
        };
        MultiPlaneContextValidator.Validate(withHumanUser).Error.Code
            .Should().Be(MultiPlaneErrors.M2MHumanUserProhibited.Code);
    }

    [Fact]
    public void Validate_UndefinedEnumValue_ThrowsArgumentOutOfRangeException()
    {
        var ctx = new StubMultiPlaneContext { Plane = (ExecutionPlane)200 };
        var act = () => MultiPlaneContextValidator.Validate(ctx);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ValidateRequiredPlane_NullGuardMismatchAndMatch_EnforcesExactPlane()
    {
        var controlCtx = new StubMultiPlaneContext { Plane = ExecutionPlane.Control };

        var actNull = () => MultiPlaneContextValidator.ValidateRequiredPlane(null!, ExecutionPlane.Control);
        actNull.Should().Throw<ArgumentNullException>();

        var actUnspecified = () => MultiPlaneContextValidator.ValidateRequiredPlane(controlCtx, ExecutionPlane.Unspecified);
        actUnspecified.Should().Throw<ArgumentException>().WithParameterName("expectedPlane");

        var mismatch = MultiPlaneContextValidator.ValidateRequiredPlane(controlCtx, ExecutionPlane.Tenant);
        mismatch.IsFailure.Should().BeTrue();
        mismatch.Error.Code.Should().Be("MultiPlane.PlaneForbidden");

        MultiPlaneContextValidator.ValidateRequiredPlane(controlCtx, ExecutionPlane.Control).IsSuccess.Should().BeTrue();
    }
}
