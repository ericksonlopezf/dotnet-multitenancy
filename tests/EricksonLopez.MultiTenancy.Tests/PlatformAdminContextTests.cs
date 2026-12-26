// Copyright © Erickson Lopez. MIT License.
using System;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public class PlatformAdminContextTests
{
    [Fact]
    public void None_ReturnsDisabledContextWithNullAuditReason()
    {
        var context = PlatformAdminContext.None;

        context.IsPlatformAdmin.Should().BeFalse();
        context.AuditReason.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_EnabledAdminWithoutAuditReason_ThrowsArgumentException(string? invalidReason)
    {
        var actDefault = () => new PlatformAdminContext();
        actDefault.Should().Throw<ArgumentException>().WithParameterName("auditReason");

        var actExplicit = () => new PlatformAdminContext(isPlatformAdmin: true, auditReason: invalidReason);
        actExplicit.Should().Throw<ArgumentException>().WithParameterName("auditReason");
    }

    [Fact]
    public void Constructor_WithExplicitArguments_SetsPropertiesCorrectly()
    {
        var context = new PlatformAdminContext(isPlatformAdmin: true, auditReason: "SOC2 Compliance Audit");

        context.IsPlatformAdmin.Should().BeTrue();
        context.AuditReason.Should().Be("SOC2 Compliance Audit");
    }

    [Fact]
    public void Constructor_WithDisabledAdminAndAuditReason_SetsPropertiesCorrectly()
    {
        var context = new PlatformAdminContext(isPlatformAdmin: false, auditReason: "Read-only Observation");

        context.IsPlatformAdmin.Should().BeFalse();
        context.AuditReason.Should().Be("Read-only Observation");

        var disabledNoReason = new PlatformAdminContext(isPlatformAdmin: false, auditReason: null);
        disabledNoReason.IsPlatformAdmin.Should().BeFalse();
        disabledNoReason.AuditReason.Should().BeNull();
    }
}
