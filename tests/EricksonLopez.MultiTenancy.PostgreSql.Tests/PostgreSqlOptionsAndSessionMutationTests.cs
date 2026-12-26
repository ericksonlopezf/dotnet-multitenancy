// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

public sealed class PostgreSqlOptionsAndSessionMutationTests
{
    [Fact]
    public void PostgreSqlRlsCatalogAuditOptions_DefaultConstructor_EnablesForceRlsAndRestrictivePolicyByDefault()
    {
        var options = new PostgreSqlRlsCatalogAuditOptions();

        options.RequireForceRls.Should().BeTrue();
        options.RequireRestrictivePolicy.Should().BeTrue();
        options.ExcludedSchemas.Should().Contain(["pg_catalog", "information_schema", "pg_toast", "migration"]);
    }

    [Fact]
    public void PostgreSqlMultiPlaneRlsOptions_DefaultConstructor_RejectsContaminatedControlPlaneByDefault()
    {
        var options = new PostgreSqlMultiPlaneRlsOptions();

        options.RejectContaminatedControlPlane.Should().BeTrue();
        options.RequireTenantInTenantPlane.Should().BeFalse();
        options.RequireCompanyInTenantPlane.Should().BeFalse();
        options.RequireCompanyInM2MPlane.Should().BeFalse();
        options.FailClosedOnUnspecifiedPlane.Should().BeFalse();
    }

    [Fact]
    public async Task PostgreSqlTenantSessionContext_NullConnectionWithEmptyTenantId_ThrowsArgumentNullExceptionBeforeFailClosedCheck()
    {
        var sessionContext = new PostgreSqlTenantSessionContext(failClosed: true);

        var setAct = async () => await sessionContext.SetSessionContextAsync(null!, Guid.Empty);
        var resetAct = async () => await sessionContext.ResetSessionContextAsync(null!);

        await setAct.Should().ThrowAsync<ArgumentNullException>();
        await resetAct.Should().ThrowAsync<ArgumentNullException>();
    }
}
