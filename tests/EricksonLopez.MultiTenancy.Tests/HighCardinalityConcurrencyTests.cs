// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.MultiTenancy.Tests;

public sealed class HighCardinalityConcurrencyTests
{
    private interface IScopedTenantWorker
    {
        Task<TenantId> ExecuteWorkAsync(TenantId expectedTenantId);
    }

    private sealed class ScopedTenantWorker : IScopedTenantWorker
    {
        private readonly ITenantContextAccessor _accessor;
        private readonly ITenantContext _tenantContext;

        public ScopedTenantWorker(ITenantContextAccessor accessor, ITenantContext tenantContext)
        {
            _accessor = accessor;
            _tenantContext = tenantContext;
        }

        public async Task<TenantId> ExecuteWorkAsync(TenantId expectedTenantId)
        {
            await Task.Yield();
            await Task.Yield();

            if (_accessor.TenantContext is null)
            {
                throw new InvalidOperationException($"Worker: Accessor TenantContext is null! Expected {expectedTenantId}");
            }

            if (_accessor.TenantContext.RequiredTenant.Id != expectedTenantId)
            {
                throw new InvalidOperationException(
                    $"Worker: Accessor contamination detected! Observed {_accessor.TenantContext.RequiredTenant.Id}, Expected {expectedTenantId}");
            }

            if (_tenantContext.RequiredTenant.Id != expectedTenantId)
            {
                throw new InvalidOperationException(
                    $"Worker: Scoped ITenantContext contamination detected! Observed {_tenantContext.RequiredTenant.Id}, Expected {expectedTenantId}");
            }

            return _accessor.TenantContext.RequiredTenant.Id;
        }
    }

    private static ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddMultiTenancy();
        services.AddScoped<IScopedTenantWorker, ScopedTenantWorker>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Validate100TenantsAcross1000ConcurrentOperations_ZeroContamination()
    {
        await using var provider = BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<ITenantScopeFactory>();

        const int tenantCount = 100;
        const int totalOperations = 1000;
        const int asyncHopsPerTask = 5;

        // 1. Arrange: Generate 100 distinct GUID-backed tenants
        var tenants = Enumerable.Range(1, tenantCount)
            .Select(i => new TenantInfo(
                TenantId.NewId(),
                $"Tenant_{i:D3}",
                connectionString: null,
                isActive: true))
            .ToArray();

        // Validate arrangement: exactly 100 distinct non-empty GUIDs
        var uniqueIds = tenants.Select(t => t.Id).Distinct().Count();
        uniqueIds.Should().Be(tenantCount);

        var anomalyLog = new ConcurrentBag<string>();
        var completedObservations = 0;

        // 2. Act: Spawn 1,000 concurrent tasks distributed across the 100 tenants
        var tasks = Enumerable.Range(0, totalOperations).Select(async opIndex =>
        {
            var assignedTenant = tenants[opIndex % tenantCount];
            var expectedTenantId = assignedTenant.Id;

            // Establish an isolated multi-tenant scope
            await using var scope = scopeFactory.CreateScope(assignedTenant);

            var worker = scope.ServiceProvider.GetRequiredService<IScopedTenantWorker>();

            for (var hop = 1; hop <= asyncHopsPerTask; hop++)
            {
                // Force an asynchronous ThreadPool context switch
                await Task.Yield();
                await Task.Yield();

                // Observe ambient context and scoped accessor
                var ambient = AmbientTenantContextHolder.Current;
                var scopedAccessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
                var scopedContext = scope.ServiceProvider.GetRequiredService<ITenantContext>();

                if (ambient is null || scopedAccessor.TenantContext is null)
                {
                    anomalyLog.Add($"Op {opIndex} Hop {hop}: Context was NULL! Expected {expectedTenantId}");
                    continue;
                }

                if (ambient.RequiredTenant.Id != expectedTenantId)
                {
                    anomalyLog.Add($"Op {opIndex} Hop {hop}: Ambient CONTAMINATION DETECTED! Observed {ambient.RequiredTenant.Id}, Expected {expectedTenantId}");
                }

                if (scopedAccessor.TenantContext.RequiredTenant.Id != expectedTenantId)
                {
                    anomalyLog.Add($"Op {opIndex} Hop {hop}: Scoped Accessor CONTAMINATION DETECTED! Observed {scopedAccessor.TenantContext.RequiredTenant.Id}, Expected {expectedTenantId}");
                }

                if (scopedContext.RequiredTenant.Id != expectedTenantId)
                {
                    anomalyLog.Add($"Op {opIndex} Hop {hop}: Scoped ITenantContext CONTAMINATION DETECTED! Observed {scopedContext.RequiredTenant.Id}, Expected {expectedTenantId}");
                }

                // Verify nested service invocation preserving context across async boundary
                try
                {
                    var observedWorkerTenantId = await worker.ExecuteWorkAsync(expectedTenantId);
                    if (observedWorkerTenantId != expectedTenantId)
                    {
                        anomalyLog.Add($"Op {opIndex} Hop {hop}: Worker returned unexpected tenant {observedWorkerTenantId}; Expected {expectedTenantId}");
                    }
                }
                catch (Exception ex)
                {
                    anomalyLog.Add($"Op {opIndex} Hop {hop}: Worker exception: {ex.Message}");
                }

                Interlocked.Increment(ref completedObservations);
            }
        });

        await Task.WhenAll(tasks);

        // 3. Assert: Verify zero contamination and zero post-execution ambient leaks
        anomalyLog.Should().BeEmpty();
        completedObservations.Should().Be(totalOperations * asyncHopsPerTask);
        AmbientTenantContextHolder.Current.Should().BeNull();
    }

    [Fact]
    public async Task Validate100Tenants_NestedChildScopesUnderHighConcurrency_ZeroAmbientContamination()
    {
        await using var provider = BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<ITenantScopeFactory>();

        const int tenantCount = 100;
        const int totalTasks = 500;

        var tenants = Enumerable.Range(1, tenantCount)
            .Select(i => new TenantInfo(
                TenantId.NewId(),
                $"NestedTenant_{i:D3}",
                connectionString: null,
                isActive: true))
            .ToArray();

        var anomalyLog = new ConcurrentBag<string>();
        var completedTasks = 0;

        var tasks = Enumerable.Range(0, totalTasks).Select(async i =>
        {
            var outerTenant = tenants[i % tenantCount];
            var innerTenant = tenants[(i + 1) % tenantCount];

            await using (var outerScope = scopeFactory.CreateScope(outerTenant))
            {
                await Task.Yield();
                var outerAmbient = AmbientTenantContextHolder.Current;
                if (outerAmbient?.RequiredTenant.Id != outerTenant.Id)
                {
                    anomalyLog.Add($"Task {i}: Initial outer ambient mismatch. Expected {outerTenant.Id}, got {outerAmbient?.RequiredTenant.Id}");
                }

                await using (var innerScope = scopeFactory.CreateScope(innerTenant))
                {
                    await Task.Yield();
                    await Task.Yield();

                    var innerAmbient = AmbientTenantContextHolder.Current;
                    if (innerAmbient?.RequiredTenant.Id != innerTenant.Id)
                    {
                        anomalyLog.Add($"Task {i}: Inner ambient mismatch. Expected {innerTenant.Id}, got {innerAmbient?.RequiredTenant.Id}");
                    }
                }

                // After inner scope disposal, ambient must revert to outerTenant
                await Task.Yield();
                var restoredAmbient = AmbientTenantContextHolder.Current;
                if (restoredAmbient?.RequiredTenant.Id != outerTenant.Id)
                {
                    anomalyLog.Add($"Task {i}: Restored outer ambient mismatch. Expected {outerTenant.Id}, got {restoredAmbient?.RequiredTenant.Id}");
                }
            }

            Interlocked.Increment(ref completedTasks);
        });

        await Task.WhenAll(tasks);

        anomalyLog.Should().BeEmpty();
        completedTasks.Should().Be(totalTasks);
        AmbientTenantContextHolder.Current.Should().BeNull();
    }
}
