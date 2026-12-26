// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.HealthChecks;
using EricksonLopez.Result;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;
using Opt = Microsoft.Extensions.Options.Options;

namespace EricksonLopez.MultiTenancy.UnitTests;

public class HealthCheckTests
{
    private sealed class NonLookupTenantStore : ITenantStore
    {
        public Task<Result<ITenantInfo>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<ITenantInfo>.Failure(TenantErrors.NotFound(tenantId)));
    }

    // MultiTenancyHealthCheck

    [Fact]
    public async Task CheckHealthAsync_NullTenantStore_DefaultRedactsDiagnosticData()
    {
        var healthCheck = new MultiTenancyHealthCheck(null);
        var context = new HealthCheckContext();

        var result = await healthCheck.CheckHealthAsync(context);

        result.Status.Should().Be(HealthStatus.Degraded);
        result.Description.Should().Be("Tenant store is not registered in the service provider.");
        result.Data.Should().BeEmpty();
    }

    [Fact]
    public async Task CheckHealthAsync_NullTenantStore_WithIncludeDiagnosticDataTrue_ExposesMetadata()
    {
        var options = Opt.Create(new MultiTenancyHealthCheckOptions
        {
            IncludeDiagnosticData = true
        });
        var healthCheck = new MultiTenancyHealthCheck(null, options);
        var context = new HealthCheckContext();

        var result = await healthCheck.CheckHealthAsync(context);

        result.Status.Should().Be(HealthStatus.Degraded);
        result.Description.Should().Be("Tenant store is not registered in the service provider.");
        result.Data["store_registered"].Should().Be(false);
        result.Data["store_type"].Should().Be("None");
        result.Data["supports_lookup"].Should().Be(false);
    }

    [Fact]
    public async Task CheckHealthAsync_CustomFailureStatus_ReturnsConfiguredStatus()
    {
        var options = Opt.Create(new MultiTenancyHealthCheckOptions
        {
            FailureStatus = HealthStatus.Unhealthy,
            IncludeDiagnosticData = true
        });
        var healthCheck = new MultiTenancyHealthCheck(null, options);
        var context = new HealthCheckContext();

        var result = await healthCheck.CheckHealthAsync(context);

        result.Status.Should().Be(HealthStatus.Unhealthy);
        result.Data["store_type"].Should().Be("None");
    }

    [Fact]
    public async Task CheckHealthAsync_WithTenantStore_DefaultRedactsAndExplicitIncludesDiagnostics()
    {
        var store = new InMemoryTenantStore();
        var context = new HealthCheckContext();

        var defaultHealthCheck = new MultiTenancyHealthCheck(store);
        var defaultResult = await defaultHealthCheck.CheckHealthAsync(context);
        defaultResult.Status.Should().Be(HealthStatus.Healthy);
        defaultResult.Description.Should().Be("Multi-tenancy subsystem and tenant store are active and ready.");
        defaultResult.Data.Should().BeEmpty();

        var diagnosticOptions = Opt.Create(new MultiTenancyHealthCheckOptions
        {
            IncludeDiagnosticData = true
        });
        var diagHealthCheck = new MultiTenancyHealthCheck(store, diagnosticOptions);
        var diagResult = await diagHealthCheck.CheckHealthAsync(context);
        diagResult.Status.Should().Be(HealthStatus.Healthy);
        diagResult.Data["store_registered"].Should().Be(true);
        diagResult.Data["store_type"].Should().Be("InMemoryTenantStore");
        diagResult.Data["supports_lookup"].Should().Be(true);

        var nonLookupCheck = new MultiTenancyHealthCheck(new NonLookupTenantStore(), diagnosticOptions);
        var nonLookupResult = await nonLookupCheck.CheckHealthAsync(context);
        nonLookupResult.Data["supports_lookup"].Should().Be(false);
    }

    [Fact]
    public async Task CheckHealthAsync_ProbeSuccess_ReturnsHealthy()
    {
        var store = new InMemoryTenantStore();
        var options = Opt.Create(new MultiTenancyHealthCheckOptions
        {
            StoreProbe = (s, ct) => Task.FromResult(true)
        });
        var healthCheck = new MultiTenancyHealthCheck(store, options);
        var context = new HealthCheckContext();

        var result = await healthCheck.CheckHealthAsync(context);

        result.Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task CheckHealthAsync_ProbeFailure_ReturnsDegraded()
    {
        var store = new InMemoryTenantStore();
        var options = Opt.Create(new MultiTenancyHealthCheckOptions
        {
            StoreProbe = (s, ct) => Task.FromResult(false)
        });
        var healthCheck = new MultiTenancyHealthCheck(store, options);
        var context = new HealthCheckContext();

        var result = await healthCheck.CheckHealthAsync(context);

        result.Status.Should().Be(HealthStatus.Degraded);
        result.Description.Should().Be("Tenant store probe check failed.");
    }

    [Fact]
    public async Task CheckHealthAsync_ProbeThrowsException_RedactsByDefaultAndExposesWhenConfigured()
    {
        var store = new InMemoryTenantStore();
        var redactedOptions = Opt.Create(new MultiTenancyHealthCheckOptions
        {
            StoreProbe = (s, ct) => throw new InvalidOperationException("Host=db.secret.internal;Password=super-secret;")
        });
        var redactedCheck = new MultiTenancyHealthCheck(store, redactedOptions);
        var context = new HealthCheckContext();

        var redactedResult = await redactedCheck.CheckHealthAsync(context);

        redactedResult.Status.Should().Be(HealthStatus.Unhealthy);
        redactedResult.Description.Should().Be("Tenant store probe threw an exception.");
        redactedResult.Description.Should().NotContain("super-secret");
        redactedResult.Exception.Should().BeNull();
        redactedResult.Data.Should().BeEmpty();

        var diagnosticOptions = Opt.Create(new MultiTenancyHealthCheckOptions
        {
            IncludeDiagnosticData = true,
            StoreProbe = (s, ct) => throw new InvalidOperationException("Store connection timed out.")
        });
        var diagnosticCheck = new MultiTenancyHealthCheck(store, diagnosticOptions);
        var diagResult = await diagnosticCheck.CheckHealthAsync(context);

        diagResult.Status.Should().Be(HealthStatus.Unhealthy);
        diagResult.Description.Should().Contain("Store connection timed out.");
        diagResult.Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task CheckHealthAsync_ProbeCanceled_RethrowsOperationCanceledException()
    {
        var store = new InMemoryTenantStore();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var preCanceledCheck = new MultiTenancyHealthCheck(store);
        var actPreCanceled = () => preCanceledCheck.CheckHealthAsync(new HealthCheckContext(), cts.Token);
        await actPreCanceled.Should().ThrowAsync<OperationCanceledException>();

        using var probeCts = new CancellationTokenSource();
        var options = Opt.Create(new MultiTenancyHealthCheckOptions
        {
            StoreProbe = (s, ct) =>
            {
                probeCts.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(true);
            }
        });
        var probeCheck = new MultiTenancyHealthCheck(store, options);
        var actProbeCanceled = () => probeCheck.CheckHealthAsync(new HealthCheckContext(), probeCts.Token);
        await actProbeCanceled.Should().ThrowAsync<OperationCanceledException>();
    }

    // MultiTenancyHealthCheckExtensions

    [Fact]
    public void AddMultiTenancyHealthCheck_NullServices_ThrowsArgumentNullException()
    {
        IServiceCollection services = null!;
        var act = () => services.AddMultiTenancyHealthCheck();
        act.Should().Throw<ArgumentNullException>().WithParameterName("services");

        var actWithConfig = () => services.AddMultiTenancyHealthCheck(opt => opt.FailureStatus = HealthStatus.Unhealthy);
        actWithConfig.Should().Throw<ArgumentNullException>().WithParameterName("services");
    }

    [Fact]
    public void AddMultiTenancyHealthCheck_RegistersIdempotentlyAsTransientAndCreatesRegistration()
    {
        var services = new ServiceCollection();
        services.AddMultiTenancyHealthCheck(options =>
        {
            options.FailureStatus = HealthStatus.Unhealthy;
        });
        services.AddMultiTenancyHealthCheck();

        var descriptors = services.Where(sd => sd.ServiceType == typeof(IHealthCheck)).ToList();
        descriptors.Should().ContainSingle();
        descriptors[0].ImplementationType.Should().Be<MultiTenancyHealthCheck>();
        descriptors[0].Lifetime.Should().Be(ServiceLifetime.Transient);

        using var provider = services.BuildServiceProvider();
        var healthCheck = provider.GetRequiredService<IHealthCheck>();
        healthCheck.Should().BeOfType<MultiTenancyHealthCheck>();

        var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<MultiTenancyHealthCheckOptions>>().Value;
        options.FailureStatus.Should().Be(HealthStatus.Unhealthy);

        var registration = MultiTenancyHealthCheckExtensions.CreateHealthCheckRegistration(
            "custom-mt",
            HealthStatus.Degraded,
            new[] { "multitenancy", "ready" });
        registration.Name.Should().Be("custom-mt");
        registration.FailureStatus.Should().Be(HealthStatus.Degraded);
        registration.Tags.Should().Contain("multitenancy");
        registration.Factory(provider).Should().BeOfType<MultiTenancyHealthCheck>();

        var actNullName = () => MultiTenancyHealthCheckExtensions.CreateHealthCheckRegistration(" ");
        actNullName.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AddMultiTenancyHealthCheck_WithoutConfigure_RegistersSuccessfully()
    {
        var services = new ServiceCollection();
        services.AddMultiTenancyHealthCheck();

        using var provider = services.BuildServiceProvider();
        var healthCheck = provider.GetRequiredService<IHealthCheck>();
        healthCheck.Should().BeOfType<MultiTenancyHealthCheck>();

        var options = provider.GetService<Microsoft.Extensions.Options.IOptions<MultiTenancyHealthCheckOptions>>();
        options.Should().BeNull();

        var defaultRegistration = MultiTenancyHealthCheckExtensions.CreateHealthCheckRegistration();
        defaultRegistration.Name.Should().Be("multitenancy");
        defaultRegistration.Factory(new ServiceCollection().BuildServiceProvider()).Should().BeOfType<MultiTenancyHealthCheck>();
    }
}
