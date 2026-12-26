// Copyright © Erickson Lopez. MIT License.
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Caching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.Caching.Tests;

public class TenantDistributedCacheServiceCollectionExtensionsTests
{
    [Fact]
    public void AddTenantDistributedCache_NullServices_ThrowsArgumentNullException()
    {
        IServiceCollection services = null!;
        var act = () => services.AddTenantDistributedCache();
        act.Should().Throw<ArgumentNullException>().WithParameterName("services");
    }

    [Fact]
    public void AddTenantDistributedCache_NoDistributedCacheRegistered_ThrowsInvalidOperationException()
    {
        var services = new ServiceCollection();
        var act = () => services.AddTenantDistributedCache();
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("IDistributedCache is not registered. Register a distributed cache provider (e.g., AddDistributedMemoryCache) prior to decorating.");
    }

    [Fact]
    public void AddTenantDistributedCache_RegistersDecoratorAsScoped()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        services.AddScoped(_ => Substitute.For<ITenantContextAccessor>());

        services.AddTenantDistributedCache();

        var cacheDescriptor = services.Last(d => d.ServiceType == typeof(IDistributedCache));
        cacheDescriptor.Lifetime.Should().Be(ServiceLifetime.Scoped);
    }

    [Fact]
    public void AddTenantDistributedCache_ResolvesDecoratorInScope()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        var accessor = Substitute.For<ITenantContextAccessor>();
        services.AddScoped(_ => accessor);

        services.AddTenantDistributedCache();

        var sp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = sp.CreateScope();
        var resolved = scope.ServiceProvider.GetRequiredService<IDistributedCache>();

        resolved.Should().NotBeNull();
        resolved.Should().BeOfType<TenantDistributedCacheDecorator>();
    }

    [Fact]
    public void AddTenantDistributedCache_MultipleCalls_IsIdempotent()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        var accessor = Substitute.For<ITenantContextAccessor>();
        services.AddScoped(_ => accessor);

        services.AddTenantDistributedCache();
        services.AddTenantDistributedCache();
        services.AddMultiTenantDistributedCache();

        var descriptors = services.Where(d => d.ServiceType == typeof(IDistributedCache)).ToList();
        descriptors.Count.Should().Be(1);

        var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var resolved = scope.ServiceProvider.GetRequiredService<IDistributedCache>();

        resolved.Should().BeOfType<TenantDistributedCacheDecorator>();
    }

    [Fact]
    public void AddMultiTenantDistributedCache_RegistersIdentically()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        var accessor = Substitute.For<ITenantContextAccessor>();
        services.AddScoped(_ => accessor);

        services.AddMultiTenantDistributedCache();

        var cacheDescriptor = services.Last(d => d.ServiceType == typeof(IDistributedCache));
        cacheDescriptor.Lifetime.Should().Be(ServiceLifetime.Scoped);

        var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var resolved = scope.ServiceProvider.GetRequiredService<IDistributedCache>();

        resolved.Should().BeOfType<TenantDistributedCacheDecorator>();
    }

    [Fact]
    public void AddTenantDistributedCache_SingletonImplementationFactory_InstantiatesInnerCacheExactlyOnceAcrossScopes()
    {
        var services = new ServiceCollection();
        var innerCacheMock = Substitute.For<IDistributedCache>();
        int factoryCallCount = 0;

        services.AddSingleton<IDistributedCache>(sp =>
        {
            factoryCallCount++;
            return innerCacheMock;
        });

        var accessor = Substitute.For<ITenantContextAccessor>();
        services.AddScoped(_ => accessor);

        services.AddTenantDistributedCache();

        var sp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using (var scope1 = sp.CreateScope())
        {
            var resolved = scope1.ServiceProvider.GetRequiredService<IDistributedCache>();
            resolved.Should().NotBeNull();
            resolved.Should().BeOfType<TenantDistributedCacheDecorator>();
        }

        using (var scope2 = sp.CreateScope())
        {
            var resolved = scope2.ServiceProvider.GetRequiredService<IDistributedCache>();
            resolved.Should().NotBeNull();
            resolved.Should().BeOfType<TenantDistributedCacheDecorator>();
        }

        using (var scope3 = sp.CreateScope())
        {
            var resolved = scope3.ServiceProvider.GetRequiredService<IDistributedCache>();
            resolved.Should().NotBeNull();
            resolved.Should().BeOfType<TenantDistributedCacheDecorator>();
        }

        factoryCallCount.Should().Be(1);
    }

    [Fact]
    public void AddTenantDistributedCache_SingletonImplementationFactory_DisposesInnerCacheWhenProviderDisposed()
    {
        var services = new ServiceCollection();
        var disposableCache = Substitute.For<IDistributedCache, IDisposable>();

        services.AddSingleton<IDistributedCache>(_ => disposableCache);
        services.AddScoped(_ => Substitute.For<ITenantContextAccessor>());

        services.AddTenantDistributedCache();

        var sp = services.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            _ = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        }

        ((IDisposable)disposableCache).DidNotReceive().Dispose();

        sp.Dispose();

        ((IDisposable)disposableCache).Received(1).Dispose();
    }

    [Fact]
    public void AddTenantDistributedCache_MultipleCallsWithImplementationFactory_DoesNotWrapDecoratorMultipleTimes()
    {
        var services = new ServiceCollection();
        var innerCacheMock = Substitute.For<IDistributedCache>();
        int factoryCallCount = 0;

        services.AddSingleton<IDistributedCache>(_ =>
        {
            factoryCallCount++;
            return innerCacheMock;
        });
        services.AddScoped(_ => Substitute.For<ITenantContextAccessor>());

        services.AddTenantDistributedCache();
        services.AddTenantDistributedCache();
        services.AddMultiTenantDistributedCache();

        var descriptors = services.Where(d => d.ServiceType == typeof(IDistributedCache)).ToList();
        descriptors.Count.Should().Be(1);

        var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var resolved = scope.ServiceProvider.GetRequiredService<IDistributedCache>();

        resolved.Should().BeOfType<TenantDistributedCacheDecorator>();
        factoryCallCount.Should().Be(1);
    }

    [Fact]
    public async Task AddTenantDistributedCache_SingletonImplementationFactory_100ConcurrentScopes_FactoryExecutesExactlyOnce()
    {
        var services = new ServiceCollection();
        var innerCacheMock = Substitute.For<IDistributedCache>();
        int factoryCallCount = 0;

        services.AddSingleton<IDistributedCache>(sp =>
        {
            Interlocked.Increment(ref factoryCallCount);
            Thread.Yield();
            return innerCacheMock;
        });

        var accessor = Substitute.For<ITenantContextAccessor>();
        var tenantContext = Substitute.For<ITenantContext>();
        var tenantInfo = Substitute.For<ITenantInfo>();
        var tenantGuid = Guid.Parse("11111111-1111-1111-1111-111111111111");
        tenantInfo.Id.Returns(new TenantId(tenantGuid));
        tenantInfo.IsActive.Returns(true);
        tenantContext.Tenant.Returns(tenantInfo);
        tenantContext.IsResolved.Returns(true);
        tenantContext.RequiredTenant.Returns(tenantInfo);
        accessor.TenantContext.Returns(tenantContext);
        services.AddScoped(_ => accessor);

        services.AddTenantDistributedCache();

        var rootProvider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        const int concurrency = 100;
        using var readyGate = new CountdownEvent(concurrency);
        var startSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolvedCaches = new IDistributedCache[concurrency];
        var tasks = new Task[concurrency];

        for (int i = 0; i < concurrency; i++)
        {
            int index = i;
            tasks[i] = Task.Run(async () =>
            {
                // Signal arrival at starting gate without blocking ThreadPool thread
                readyGate.Signal();
                await startSignal.Task;

                using var scope = rootProvider.CreateScope();
                var cache = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
                resolvedCaches[index] = cache;
            });
        }

        // Wait until all 100 tasks are aligned at the starting gate before firing
        var allReady = readyGate.Wait(TimeSpan.FromSeconds(5));
        allReady.Should().BeTrue("All 100 tasks must reach the starting gate within 5 seconds");

        // Release all 100 tasks simultaneously
        startSignal.SetResult();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

        factoryCallCount.Should().Be(1);
        resolvedCaches.Should().AllSatisfy(c =>
        {
            c.Should().NotBeNull();
            c.Should().BeOfType<TenantDistributedCacheDecorator>();
        });

        // Verify operations from different scopes delegate to the same single inner cache instance
        resolvedCaches[0].Get("key-from-scope-0");
        resolvedCaches[99].Get("key-from-scope-99");
        innerCacheMock.Received(1).Get($"t:{tenantGuid:N}:key-from-scope-0");
        innerCacheMock.Received(1).Get($"t:{tenantGuid:N}:key-from-scope-99");
    }

    [Fact]
    public void AddTenantDistributedCache_Called5TimesRepeatedly_DoesNotDuplicateDecoratorsAndDecoratesProperly()
    {
        var services = new ServiceCollection();
        var innerCacheMock = Substitute.For<IDistributedCache>();
        int factoryCallCount = 0;

        services.AddSingleton<IDistributedCache>(_ =>
        {
            factoryCallCount++;
            return innerCacheMock;
        });

        var accessor = Substitute.For<ITenantContextAccessor>();
        var tenantContext = Substitute.For<ITenantContext>();
        var tenantInfo = Substitute.For<ITenantInfo>();
        var tenantGuid = Guid.Parse("22222222-2222-2222-2222-222222222222");
        tenantInfo.Id.Returns(new TenantId(tenantGuid));
        tenantInfo.IsActive.Returns(true);
        tenantContext.Tenant.Returns(tenantInfo);
        tenantContext.IsResolved.Returns(true);
        tenantContext.RequiredTenant.Returns(tenantInfo);
        accessor.TenantContext.Returns(tenantContext);
        services.AddScoped(_ => accessor);

        // Call 5 times repeatedly + 2 aliases
        services.AddTenantDistributedCache();
        services.AddTenantDistributedCache();
        services.AddTenantDistributedCache();
        services.AddTenantDistributedCache();
        services.AddTenantDistributedCache();
        services.AddMultiTenantDistributedCache();
        services.AddMultiTenantDistributedCache();

        var cacheDescriptors = services.Where(d => d.ServiceType == typeof(IDistributedCache)).ToList();
        cacheDescriptors.Count.Should().Be(1);
        var markerDescriptors = services.Where(d => d.ServiceType == typeof(InnerDistributedCacheMarker)).ToList();
        markerDescriptors.Count.Should().Be(1);

        var sp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = sp.CreateScope();
        var resolved = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        resolved.Should().BeOfType<TenantDistributedCacheDecorator>();
        factoryCallCount.Should().Be(1);

        // Verify key prefixing: only a single prefix is prepended (no nested t:guid:t:guid:key)
        resolved.Get("my-adversarial-key");
        var expectedPhysicalKey = $"t:{tenantGuid:N}:my-adversarial-key";
        innerCacheMock.Received(1).Get(expectedPhysicalKey);
        innerCacheMock.DidNotReceive().Get(Arg.Is<string>(k => k.Contains($"t:{tenantGuid:N}:t:{tenantGuid:N}:")));
    }

    [Fact]
    public void AddTenantDistributedCache_ScopeValidation_ChildAndNestedScopesPass_RootContainerThrowsInvalidOperationException()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        services.AddScoped<ITenantContextAccessor>(_ => Substitute.For<ITenantContextAccessor>());

        services.AddTenantDistributedCache();

        var rootProvider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        // 1. Root container resolution MUST fail when ValidateScopes = true because IDistributedCache is Scoped
        var actRoot = () => rootProvider.GetRequiredService<IDistributedCache>();
        actRoot.Should().Throw<InvalidOperationException>()
            .WithMessage("*Cannot resolve scoped service*");

        // 2. Child scope resolution MUST succeed cleanly under ValidateScopes = true
        using (var scope = rootProvider.CreateScope())
        {
            var scopedCache = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
            scopedCache.Should().NotBeNull();
            scopedCache.Should().BeOfType<TenantDistributedCacheDecorator>();

            // 3. Nested child scope resolution MUST also succeed cleanly
            using (var nestedScope = scope.ServiceProvider.CreateScope())
            {
                var nestedCache = nestedScope.ServiceProvider.GetRequiredService<IDistributedCache>();
                nestedCache.Should().NotBeNull();
                nestedCache.Should().BeOfType<TenantDistributedCacheDecorator>();
                nestedCache.Should().NotBeSameAs(scopedCache);
            }
        }
    }

    [Fact]
    public void AddTenantDistributedCache_ScopeValidation_RootResolutionPermittedWhenValidateScopesFalse()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        // Accessor registered as singleton for root container resolution when ValidateScopes = false
        services.AddSingleton<ITenantContextAccessor>(_ => Substitute.For<ITenantContextAccessor>());

        services.AddTenantDistributedCache();

        var rootProvider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = false,
            ValidateOnBuild = false
        });

        var rootCache = rootProvider.GetRequiredService<IDistributedCache>();
        rootCache.Should().NotBeNull();
        rootCache.Should().BeOfType<TenantDistributedCacheDecorator>();
    }

    [Fact]
    public void AddTenantDistributedCache_RootContainerDisposal_ImplementationFactory_DisposableInnerCacheReceivesExactlyOneDispose()
    {
        var services = new ServiceCollection();
        var disposableCache = Substitute.For<IDistributedCache, IDisposable>();
        int factoryCallCount = 0;

        services.AddSingleton<IDistributedCache>(_ =>
        {
            factoryCallCount++;
            return disposableCache;
        });
        services.AddScoped(_ => Substitute.For<ITenantContextAccessor>());

        services.AddTenantDistributedCache();

        var sp = services.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            _ = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        }

        factoryCallCount.Should().Be(1);
        ((IDisposable)disposableCache).Received(0).Dispose();

        // Dispose root container
        sp.Dispose();

        ((IDisposable)disposableCache).Received(1).Dispose();

        // Additional dispose call on already-disposed container does not multiply inner dispose calls
        sp.Dispose();
        ((IDisposable)disposableCache).Received(1).Dispose();
    }

    private sealed class AsyncTrackingDisposableCache : IDistributedCache, IAsyncDisposable
    {
        public int DisposeAsyncCount { get; private set; }
        public byte[]? Get(string key) => null;
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult<byte[]?>(null);
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) { }
        public Task RemoveAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { }
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Task.CompletedTask;
        public ValueTask DisposeAsync()
        {
            DisposeAsyncCount++;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task AddTenantDistributedCache_RootContainerDisposal_ImplementationFactory_AsyncDisposableInnerCacheReceivesExactlyOneDisposeAsync()
    {
        var services = new ServiceCollection();
        var asyncDisposableCache = new AsyncTrackingDisposableCache();
        int factoryCallCount = 0;

        services.AddSingleton<IDistributedCache>(_ =>
        {
            factoryCallCount++;
            return asyncDisposableCache;
        });
        services.AddScoped(_ => Substitute.For<ITenantContextAccessor>());

        services.AddTenantDistributedCache();

        var sp = services.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            _ = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        }

        factoryCallCount.Should().Be(1);
        asyncDisposableCache.DisposeAsyncCount.Should().Be(0);

        // Asynchronously dispose root container
        await sp.DisposeAsync();

        asyncDisposableCache.DisposeAsyncCount.Should().Be(1);
    }

    private sealed class TrackingDisposableCache : IDistributedCache, IDisposable
    {
        public int DisposeCount { get; private set; }
        public byte[]? Get(string key) => null;
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult<byte[]?>(null);
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) { }
        public Task RemoveAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { }
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Task.CompletedTask;
        public void Dispose() => DisposeCount++;
    }

    [Fact]
    public void AddTenantDistributedCache_RootContainerDisposal_ImplementationType_DisposableInnerCacheReceivesExactlyOneDispose()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDistributedCache, TrackingDisposableCache>();
        services.AddScoped(_ => Substitute.For<ITenantContextAccessor>());

        services.AddTenantDistributedCache();

        var sp = services.BuildServiceProvider();
        TrackingDisposableCache innerInstance;
        using (var scope = sp.CreateScope())
        {
            _ = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
            innerInstance = (TrackingDisposableCache)scope.ServiceProvider.GetRequiredService<InnerDistributedCacheMarker>().Cache;
        }

        innerInstance.DisposeCount.Should().Be(0);

        sp.Dispose();

        // Must be exactly 1, NOT 2 (InnerDistributedCacheMarker has disposeInner: false for ImplementationType)
        innerInstance.DisposeCount.Should().Be(1);
    }

    [Fact]
    public void AddTenantDistributedCache_RootContainerDisposal_ImplementationInstance_DoesNotDisposeExternalInstance()
    {
        var services = new ServiceCollection();
        var disposableCache = Substitute.For<IDistributedCache, IDisposable>();

        services.AddSingleton<IDistributedCache>(disposableCache);
        services.AddScoped(_ => Substitute.For<ITenantContextAccessor>());

        services.AddTenantDistributedCache();

        var sp = services.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            _ = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        }

        sp.Dispose();

        // ImplementationInstance lifetime is managed externally, container must NOT dispose it
        ((IDisposable)disposableCache).DidNotReceive().Dispose();
    }

    [Fact]
    public void AddTenantDistributedCache_ScopedImplementationFactory_DisposedOnScopeDisposalNotRoot()
    {
        var services = new ServiceCollection();
        var disposableCache = Substitute.For<IDistributedCache, IDisposable>();

        services.AddScoped<IDistributedCache>(_ => disposableCache);
        services.AddScoped(_ => Substitute.For<ITenantContextAccessor>());

        services.AddTenantDistributedCache();

        var sp = services.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            _ = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
            ((IDisposable)disposableCache).DidNotReceive().Dispose();
        }

        // Scope disposal must dispose scoped inner cache
        ((IDisposable)disposableCache).Received(1).Dispose();

        sp.Dispose();
        // Root disposal must not dispose it again
        ((IDisposable)disposableCache).Received(1).Dispose();
    }

    [Fact]
    public void MT_ADV_030_042_KeyedServiceCoexistenceAndPostDecorationProviderOverride_RedecoratesNewProvider()
    {
        var services = new ServiceCollection();
        var memoryProvider = Substitute.For<IDistributedCache>();
        var redisProvider = Substitute.For<IDistributedCache>();
        var keyedProvider = Substitute.For<IDistributedCache>();

        services.AddKeyedSingleton<IDistributedCache>("secondary-keyed", keyedProvider);
        services.AddSingleton<IDistributedCache>(memoryProvider);
        services.AddTenantDistributedCache();

        // Registering a new IDistributedCache provider AFTER AddTenantDistributedCache and calling AddTenantDistributedCache again
        // must re-decorate the new provider rather than leaving it undecorated!
        services.AddSingleton<IDistributedCache>(redisProvider);
        services.AddTenantDistributedCache();

        var nonKeyedDescriptors = services.Where(d => !d.IsKeyedService && d.ServiceType == typeof(IDistributedCache)).ToList();
        nonKeyedDescriptors.Should().ContainSingle();

        var tenantId = TenantId.NewId();
        var tenantInfo = new TenantInfo(tenantId, "acme");
        var accessor = Substitute.For<ITenantContextAccessor>();
        var ctx = Substitute.For<ITenantContext>();
        ctx.IsResolved.Returns(true);
        ctx.Tenant.Returns(tenantInfo);
        ctx.RequiredTenant.Returns(tenantInfo);
        accessor.TenantContext.Returns(ctx);
        services.AddScoped(_ => accessor);

        using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = sp.CreateScope();

        var cache = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        cache.Should().BeOfType<TenantDistributedCacheDecorator>();
        cache.Get("probe");

        redisProvider.Received(1).Get($"t:{tenantId.Value:N}:probe");
        memoryProvider.DidNotReceive().Get(Arg.Any<string>());
        scope.ServiceProvider.GetRequiredKeyedService<IDistributedCache>("secondary-keyed").Should().BeSameAs(keyedProvider);
    }

    [Fact]
    public async Task InnerDistributedCacheMarker_SyncAndAsyncDisposalAndNullGuard_DisposesOwnedFactoryInstancesOnly()
    {
        var markerType = typeof(TenantDistributedCacheDecorator).Assembly.GetType("EricksonLopez.MultiTenancy.Caching.InnerDistributedCacheMarker")!;
        Action actNull = () => Activator.CreateInstance(markerType, null, true);
        actNull.Should().Throw<System.Reflection.TargetInvocationException>().WithInnerException<ArgumentNullException>();

        var syncDisposed = 0;
        var asyncDisposed = 0;

        // 1. Factory-created IDisposable cache disposed via sync Dispose() and via DisposeAsync() fallback
        foreach (var useAsyncDispose in new[] { false, true })
        {
            var s = new ServiceCollection();
            s.AddSingleton<IDistributedCache>(_ => new SyncDisposableCache(() => syncDisposed++));
            s.AddScoped(_ => Substitute.For<ITenantContextAccessor>());
            s.AddTenantDistributedCache();
            var sp = s.BuildServiceProvider();
            using (var scope = sp.CreateScope()) { _ = scope.ServiceProvider.GetRequiredService<IDistributedCache>(); }
            if (useAsyncDispose) { await sp.DisposeAsync(); } else { sp.Dispose(); }
        }
        syncDisposed.Should().Be(2);

        // 2. Factory-created IAsyncDisposable cache disposed via DisposeAsync()
        var sAsync = new ServiceCollection();
        sAsync.AddSingleton<IDistributedCache>(_ => new AsyncDisposableCache(() => asyncDisposed++));
        sAsync.AddScoped(_ => Substitute.For<ITenantContextAccessor>());
        sAsync.AddTenantDistributedCache();
        await using (var spAsync = sAsync.BuildServiceProvider())
        {
            using var scope = spAsync.CreateScope();
            _ = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        }
        asyncDisposed.Should().Be(1);

        // 3. Externally owned instance (ImplementationInstance) is NOT disposed by marker
        var externalCache = new SyncDisposableCache(() => syncDisposed++);
        var sExt = new ServiceCollection();
        sExt.AddSingleton<IDistributedCache>(externalCache);
        sExt.AddScoped(_ => Substitute.For<ITenantContextAccessor>());
        sExt.AddTenantDistributedCache();
        await using (var spExt = sExt.BuildServiceProvider())
        {
            using var scope = spExt.CreateScope();
            _ = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        }
        syncDisposed.Should().Be(2);
    }

    private sealed class SyncDisposableCache(Action onDispose) : IDistributedCache, IDisposable
    {
        public byte[]? Get(string key) => null;
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult<byte[]?>(null);
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) { }
        public Task RemoveAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { }
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Task.CompletedTask;
        public void Dispose() => onDispose();
    }

    private sealed class AsyncDisposableCache(Action onDisposeAsync) : IDistributedCache, IAsyncDisposable
    {
        public byte[]? Get(string key) => null;
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult<byte[]?>(null);
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) { }
        public Task RemoveAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { }
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() { onDisposeAsync(); return ValueTask.CompletedTask; }
    }
}

