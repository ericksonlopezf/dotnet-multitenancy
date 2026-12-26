// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Features;
using EricksonLopez.MultiTenancy.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.MultiTenancy.Tests;

public sealed class MultiTenantJobExecutorAndFeatureFlagTests
{
    [Fact]
    public async Task ForEachActiveCompanyAsync_IsolatesTenantCompanyContextPerIterationAndRestoresAmbientScope()
    {
        var tenantA = TenantId.NewId();
        var companyA = Guid.NewGuid();
        var tenantB = TenantId.NewId();
        var companyB = Guid.NewGuid();
        var failingCompany = Guid.NewGuid();

        StubCompanyDiscoveryService.ConfiguredScopes =
        [
            new TenantCompanyScope(tenantA, companyA),
            new TenantCompanyScope(tenantA, failingCompany),
            new TenantCompanyScope(tenantB, companyB)
        ];

        var services = new ServiceCollection();
        services.AddMultiTenantJobExecutor<StubCompanyDiscoveryService>();
        await using var provider = services.BuildServiceProvider();

        var accessor = provider.GetRequiredService<IMultiPlaneContextAccessor>();
        var executor = provider.GetRequiredService<IMultiTenantJobExecutor>();

        var observed = new List<(ExecutionPlane Plane, Guid Tenant, Guid Company)>();
        var succeeded = await executor.ForEachActiveCompanyAsync(
            "daily-close",
            (scope, sp, _) =>
            {
                if (scope.CompanyId == failingCompany)
                {
                    throw new InvalidOperationException("Simulated single-company failure.");
                }

                var current = sp.GetRequiredService<IMultiPlaneContext>();
                var companyCtx = (ICompanyContext)current;
                observed.Add((current.Plane, current.TenantId.Value, companyCtx.CompanyId!.Value));
                return Task.CompletedTask;
            });

        succeeded.Should().Be(2);
        observed.Should().Equal(
            (ExecutionPlane.Tenant, tenantA.Value, companyA),
            (ExecutionPlane.Tenant, tenantB.Value, companyB));

        // Ambient context after completion must not retain any tenant contamination
        accessor.Current.HasTenantContext.Should().BeFalse();
    }

    [Fact]
    public void FeatureFlag_NormalizesWhitespaceAndComparesCaseInsensitively()
    {
        var left = new FeatureFlag("  multi_currency  ");
        var right = new FeatureFlag("MULTI_CURRENCY");

        left.IsEmpty.Should().BeFalse();
        left.Should().Be(right);
        (left == right).Should().BeTrue();
        default(FeatureFlag).IsEmpty.Should().BeTrue();
    }
}
