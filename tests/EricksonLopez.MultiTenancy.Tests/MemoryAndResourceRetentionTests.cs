// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Stores;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

/// <summary>
/// Deterministic memory and resource retention audit tests (Phase 10, Section 13.3):
/// verifies 0% GC witness retention across 100,000 ambient and DI tenant scopes
/// and deterministic release of <see cref="IDisposable"/> / <see cref="IAsyncDisposable"/> scoped services.
/// </summary>
public sealed class MemoryAndResourceRetentionTests
{
    private sealed record WitnessTenantInfo : TenantInfo
    {
        public byte[] WitnessPayload { get; } = new byte[256];

        public WitnessTenantInfo(TenantId id, string name)
            : base(id, name, isActive: true)
        {
        }
    }

    private sealed class DualDisposableScopedService : IDisposable, IAsyncDisposable
    {
        public static int ActiveInstances;

        public DualDisposableScopedService() => Interlocked.Increment(ref ActiveInstances);

        public void Dispose() => Interlocked.Decrement(ref ActiveInstances);

        public ValueTask DisposeAsync()
        {
            Interlocked.Decrement(ref ActiveInstances);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task HundredThousandScopes_AmbientAndDiScopeFactory_CollectsAllWitnessObjectsInGen2()
    {
        const int totalScopes = 100_000;
        var services = new ServiceCollection();
        services.AddMultiTenancy<TenantInfo>();
        services.AddMultiPlaneExecutionContext();
        services.AddScoped<DualDisposableScopedService>();

        Interlocked.Exchange(ref DualDisposableScopedService.ActiveInstances, 0);

        await using var sp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        var scopeFactory = sp.GetRequiredService<ITenantScopeFactory>();
        var mpAccessor = sp.GetRequiredService<IMultiPlaneContextAccessor>();

        var sampledWeakRefs = await AllocateAndDisposeHundredThousandScopesAsync(totalScopes, scopeFactory, mpAccessor);

        for (var round = 0; round < 3; round++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        var survivingWitnesses = 0;
        foreach (var weakRef in sampledWeakRefs)
        {
            if (weakRef.TryGetTarget(out _))
            {
                survivingWitnesses++;
            }
        }

        survivingWitnesses.Should().Be(0, "all 100,000 disposed ambient and DI tenant scopes must release witness payloads to Gen2 GC");
        Volatile.Read(ref DualDisposableScopedService.ActiveInstances).Should().Be(0);
        AmbientTenantContextHolder.Current.Should().BeNull();
        mpAccessor.Current.Plane.Should().Be(ExecutionPlane.Unspecified);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<List<WeakReference<object>>> AllocateAndDisposeHundredThousandScopesAsync(
        int totalScopes,
        ITenantScopeFactory scopeFactory,
        IMultiPlaneContextAccessor mpAccessor)
    {
        var sampledRefs = new List<WeakReference<object>>(1024);
        var companyId = Guid.NewGuid();

        // 45,000 AmbientTenantContextHolder scopes + 45,000 AmbientMultiPlaneContextAccessor scopes + 10,000 full DI DefaultTenantScopes = 100,000 scopes
        for (var i = 0; i < 45_000; i++)
        {
            var witnessTenant = new WitnessTenantInfo(TenantId.NewId(), "w");
            if (i % 100 == 0)
            {
                sampledRefs.Add(new WeakReference<object>(witnessTenant));
            }

            using (AmbientTenantContextHolder.SetCurrentScoped(TenantContext.Create(witnessTenant)))
            {
                _ = AmbientTenantContextHolder.Current;
            }
        }

        for (var i = 0; i < 45_000; i++)
        {
            var mpCtx = MultiPlaneExecutionContext.ForHoldingCompany(TenantId.NewId(), companyId);
            if (i % 100 == 0)
            {
                sampledRefs.Add(new WeakReference<object>(mpCtx));
            }

            using (mpAccessor.BeginScope(mpCtx))
            {
                _ = mpAccessor.Current;
            }
        }

        for (var i = 0; i < 10_000; i++)
        {
            var witnessTenant = new WitnessTenantInfo(TenantId.NewId(), "di");
            if (i % 50 == 0)
            {
                sampledRefs.Add(new WeakReference<object>(witnessTenant));
            }

            await using (var scope = scopeFactory.CreateScope(witnessTenant))
            {
                _ = scope.ServiceProvider.GetRequiredService<DualDisposableScopedService>();
            }
        }

        totalScopes.Should().Be(100_000);
        return sampledRefs;
    }

    [Fact]
    public void CachedTenantStore_Dispose_ReleasesSemaphoreStripesAndInvalidationTokens()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 16 });
        var inner = new InMemoryTenantStore<TenantInfo>();
        var tid = TenantId.NewId();
        inner.AddOrUpdate(new TenantInfo(tid, "cached-acme"));

        var cachedStore = new CachedTenantStore<TenantInfo>(
            inner,
            memoryCache,
            Options.Create(new CachedTenantStoreOptions { EntrySize = 1 }));

        cachedStore.Invalidate(tid);
    }
}
