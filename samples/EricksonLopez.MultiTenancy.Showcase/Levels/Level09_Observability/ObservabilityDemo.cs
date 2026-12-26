// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.HealthChecks;
using EricksonLopez.MultiTenancy.OpenTelemetry;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level09_Observability;

public static class ObservabilityDemo
{
    public static void ConfigureObservabilityServices(IServiceCollection services)
    {
        services.AddMultiTenancyOpenTelemetry();

        services.AddMultiTenancyHealthCheck(options =>
        {
            options.FailureStatus = HealthStatus.Degraded;
            options.IncludeDiagnosticData = true;
            options.StoreProbe = async (store, cancellationToken) =>
            {
                var testQuery = await store.GetTenantAsync(SeedTenants.AcmeId, cancellationToken);
                return testQuery.IsSuccess;
            };
        });

        Console.WriteLine($"Register ActivitySource: '{TenantActivitySource.ActivitySourceName}'");
        Console.WriteLine($"Register Meter: '{TenantMetrics.MeterName}' ({TenantMetrics.MeterVersion})");
    }

    public static void DemonstrateTelemetryWorkflow(ITenantContext tenantContext)
    {
        Console.WriteLine("--- Demonstrating OpenTelemetry Distributed Tracing & Metrics ---");

        // Ensure an ActivityListener exists so StartActivity produces an Activity in console showcase
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == TenantActivitySource.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        using var activity = TenantActivitySource.Source.StartActivity("ProcessTenantOrder");
        if (activity is not null)
        {
            activity.EnrichWithTenant(tenantContext);

            if (tenantContext.IsResolved)
            {
                activity.SetTenantBaggage(tenantContext.RequiredTenant.Id);
                TenantMetrics.RecordResolutionSuccess(
                    strategyName: "ClaimTenantResolutionStrategy",
                    source: tenantContext.Source,
                    durationMs: 1.45);
            }
            else
            {
                var error = TenantErrors.Unresolved;
                activity.RecordTenantResolutionFailure(error, strategyName: "HeaderTenantResolutionStrategy");

                TenantMetrics.RecordResolutionFailure(
                    strategyName: "HeaderTenantResolutionStrategy",
                    errorCode: error.Code,
                    durationMs: 0.82);

                TenantMetrics.RecordResolutionConflict(
                    firstStrategy: "ClaimTenantResolutionStrategy",
                    secondStrategy: "HeaderTenantResolutionStrategy");
            }
        }

        // Verify TenantTraceEnricher & nested tag/baggage constants
        ITenantTraceEnricher enricher = new TenantTraceEnricher();
        enricher.Enrich(tenantContext);
        _ = TenantActivitySource.Tags.TenantId;
        _ = TenantActivitySource.Baggage.TenantId;
    }

    public static async Task RunAllLevel9Async(CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 9: Observability & Health Checks ===");

        var services = new ServiceCollection();
        services.AddMultiTenancy();
        services.AddInMemoryTenantStore<TenantInfo>(store => store.AddOrUpdate(SeedTenants.CreateAcme()));
        ConfigureObservabilityServices(services);

        await using var sp = services.BuildServiceProvider();
        var store = sp.GetRequiredService<ITenantStore>();

        var resolvedCtx = TenantContext.Create(SeedTenants.CreateAcme(), TenantResolutionSource.JwtClaim);
        DemonstrateTelemetryWorkflow(resolvedCtx);
        DemonstrateTelemetryWorkflow(TenantContext.Empty);

        // MultiTenancyHealthCheckExtensions.CreateHealthCheckRegistration + MultiTenancyHealthCheck
        var registration = MultiTenancyHealthCheckExtensions.CreateHealthCheckRegistration(
            name: "multitenancy-showcase",
            failureStatus: HealthStatus.Unhealthy,
            tags: ["ready", "tenant"]);

        var healthCheck = new MultiTenancyHealthCheck(store);
        var healthResult = await healthCheck.CheckHealthAsync(new HealthCheckContext { Registration = registration }, ct);
        Console.WriteLine($"HealthCheck '{registration.Name}' status: {healthResult.Status}");
    }
}
