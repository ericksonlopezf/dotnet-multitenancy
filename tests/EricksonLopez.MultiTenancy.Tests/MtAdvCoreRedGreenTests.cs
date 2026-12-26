// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Jobs;
using EricksonLopez.MultiTenancy.Stores;
using EricksonLopez.MultiTenancy.Tests;
using EricksonLopez.Result;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MtAdvCoreRedGreenTests
{
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class AsyncOnlyScopedResource : IAsyncDisposable
    {
        public int AsyncDisposeCount { get; private set; }

        public ValueTask DisposeAsync()
        {
            AsyncDisposeCount++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingServiceScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new ThrowingServiceScope();

        private sealed class ThrowingServiceScope : IServiceScope
        {
            public bool IsDisposed { get; private set; }
            public IServiceProvider ServiceProvider => new ThrowingServiceProvider();
            public void Dispose() => IsDisposed = true;
        }

        private sealed class ThrowingServiceProvider : IServiceProvider
        {
            public object? GetService(Type serviceType) =>
                throw new InvalidOperationException("Simulated DI failure during CreateScope.");
        }
    }

    private sealed class NullReturningDiscoveryService : ITenantCompanyDiscoveryService
    {
        public Task<IReadOnlyList<TenantCompanyScope>> GetActiveCompaniesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TenantCompanyScope>>(null!);
    }

    [Fact]
    public void MT_ADV_009_TddRedRefutation_PlatformAdminContext_DefaultInDiAndRequiresAuditReason()
    {
        var services = new ServiceCollection();
        services.AddMultiTenancy();
        using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = sp.CreateScope();

        var admin = scope.ServiceProvider.GetService<IPlatformAdminContext>();
        admin.Should().NotBeNull();
        admin!.IsPlatformAdmin.Should().BeFalse();

        Action noReason = () => _ = new PlatformAdminContext(isPlatformAdmin: true, auditReason: "");
        noReason.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task MT_ADV_023_ScopedTenantContextAccessor_NullAssignmentAnd64ThreadContention_EnforcesSingleAtomicAssignment()
    {
        var accessor = new ScopedTenantContextAccessor();
        Action assignNull = () => accessor.TenantContext = null;
        assignNull.Should().Throw<ArgumentNullException>();

        var valid = TenantContext.Create(new TenantInfo(TenantId.NewId(), "acme"), TenantResolutionSource.JwtClaim);
        accessor.TenantContext = valid;
        accessor.TenantContext.Should().BeSameAs(valid);

        // 64-thread barrier contention: 32 concurrent writers + 32 concurrent readers
        var contestedAccessor = new ScopedTenantContextAccessor();
        using var startGate = new ManualResetEventSlim(false);
        var writerSuccesses = 0;
        var writerRejections = 0;
        var tornReads = 0;

        var writerTasks = Enumerable.Range(0, 32).Select(i => Task.Run(() =>
        {
            var ctx = TenantContext.Create(new TenantInfo(TenantId.NewId(), $"tenant-{i}"), TenantResolutionSource.Header);
            startGate.Wait();
            try
            {
                contestedAccessor.TenantContext = ctx;
                Interlocked.Increment(ref writerSuccesses);
            }
            catch (InvalidOperationException)
            {
                Interlocked.Increment(ref writerRejections);
            }
        }));

        var readerTasks = Enumerable.Range(0, 32).Select(_ => Task.Run(() =>
        {
            startGate.Wait();
            ITenantContext? firstObserved = null;
            for (var spin = 0; spin < 64; spin++)
            {
                var current = contestedAccessor.TenantContext;
                if (current is not null)
                {
                    firstObserved ??= current;
                    if (!ReferenceEquals(current, firstObserved))
                    {
                        Interlocked.Increment(ref tornReads);
                    }
                }
            }
        }));

        startGate.Set();
        await Task.WhenAll(writerTasks.Concat(readerTasks));

        writerSuccesses.Should().Be(1);
        writerRejections.Should().Be(31);
        tornReads.Should().Be(0);
        contestedAccessor.TenantContext.Should().NotBeNull();
    }

    [Fact]
    public async Task MT_ADV_024_And_027_DefaultTenantScopeFactory_SynchronizesMultiPlaneAndDisposesAsyncScopedServices()
    {
        var resourceHolder = new List<AsyncOnlyScopedResource>();
        var services = new ServiceCollection();
        services.AddMultiTenancy<TenantInfo>();
        services.AddMultiPlaneExecutionContext();
        services.AddScoped(_ =>
        {
            var r = new AsyncOnlyScopedResource();
            lock (resourceHolder)
            {
                resourceHolder.Add(r);
            }
            return r;
        });

        await using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var scopeFactory = sp.GetRequiredService<ITenantScopeFactory>();
        var mpAccessor = sp.GetRequiredService<IMultiPlaneContextAccessor>();
        var tenant = new TenantInfo(TenantId.NewId(), "bg-tenant");

        await using (var scope = scopeFactory.CreateScope(tenant))
        {
            var resource = scope.ServiceProvider.GetRequiredService<AsyncOnlyScopedResource>();
            resource.AsyncDisposeCount.Should().Be(0);

            AmbientTenantContextHolder.Current.Should().NotBeNull();
            AmbientTenantContextHolder.Current!.RequiredTenant.Id.Should().Be(tenant.Id);

            mpAccessor.Current.Plane.Should().Be(ExecutionPlane.Tenant);
            mpAccessor.Current.TenantId.Should().Be(tenant.Id);
            mpAccessor.Current.IsBackgroundExecution.Should().BeTrue();
        }

        resourceHolder.Should().ContainSingle();
        resourceHolder[0].AsyncDisposeCount.Should().Be(1);
        AmbientTenantContextHolder.Current.Should().BeNull();
        mpAccessor.Current.Plane.Should().Be(ExecutionPlane.Unspecified);

        // Exception path during CreateScope cleans up inner scope cleanly
        var throwingFactory = new DefaultTenantScopeFactory(new ThrowingServiceScopeFactory());
        Action throwingAct = () => throwingFactory.CreateScope(tenant);
        throwingAct.Should().Throw<InvalidOperationException>();
        AmbientTenantContextHolder.Current.Should().BeNull();
    }

    [Fact]
    public void MT_ADV_025_OutOfOrderAmbientScopeDisposal_MustNotLeakOuterOrInnerTenant()
    {
        // Multi-plane ambient scope out-of-order disposal
        var accessor = new AmbientMultiPlaneContextAccessor();
        var ctxA = MultiPlaneExecutionContext.ForTenant(TenantId.NewId());
        var ctxB = MultiPlaneExecutionContext.ForTenant(TenantId.NewId());

        var s1 = accessor.BeginScope(ctxA);
        var s2 = accessor.BeginScope(ctxB);

        s1.Dispose();
        accessor.Current.Should().BeSameAs(ctxB);
        s2.Dispose();
        s2.Dispose();

        accessor.Current.Plane.Should().Be(ExecutionPlane.Unspecified);
        accessor.Current.TenantId.IsEmpty.Should().BeTrue();

        // AmbientTenantContextHolder.SetCurrentScoped out-of-order disposal
        var tA = TenantContext.Create(new TenantInfo(TenantId.NewId(), "outer"));
        var tB = TenantContext.Create(new TenantInfo(TenantId.NewId(), "inner"));

        var ts1 = AmbientTenantContextHolder.SetCurrentScoped(tA);
        var ts2 = AmbientTenantContextHolder.SetCurrentScoped(tB);

        ts1.Dispose();
        AmbientTenantContextHolder.Current.Should().BeSameAs(tB);
        ts2.Dispose();
        ts2.Dispose();

        AmbientTenantContextHolder.Current.Should().BeNull();
    }

    [Fact]
    public async Task MT_ADV_026_OrphanedFireAndForgetChildTask_ObservesClearedContextAfterParentScopeDisposal()
    {
        var mpAccessor = new AmbientMultiPlaneContextAccessor();
        var tenant = new TenantInfo(TenantId.NewId(), "transient-parent");
        var tenantCtx = TenantContext.Create(tenant);
        var mpCtx = MultiPlaneExecutionContext.ForTenant(tenant.Id);

        var childStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var parentDisposed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<(ITenantContext? TenantAfterDispose, ExecutionPlane PlaneAfterDispose)> orphanedTask;

        using (AmbientTenantContextHolder.SetCurrentScoped(tenantCtx))
        using (mpAccessor.BeginScope(mpCtx))
        {
            orphanedTask = Task.Run(async () =>
            {
                AmbientTenantContextHolder.Current.Should().BeSameAs(tenantCtx);
                mpAccessor.Current.TenantId.Should().Be(tenant.Id);

                childStarted.SetResult(true);
                await parentDisposed.Task;

                return ((ITenantContext?)AmbientTenantContextHolder.Current, mpAccessor.Current.Plane);
            });

            await childStarted.Task;
        }

        parentDisposed.SetResult(true);
        var (tenantAfter, planeAfter) = await orphanedTask;

        tenantAfter.Should().BeNull("disposing the parent scope node must invalidate inherited child execution contexts");
        planeAfter.Should().Be(ExecutionPlane.Unspecified);
    }

    [Fact]
    public async Task MT_ADV_028_And_029_MultiTenantJobExecutor_EnforcesStoreActiveCheckPopulatesContextsAndPassesScopeValidation()
    {
        var activeId = TenantId.NewId();
        var inactiveId = TenantId.NewId();
        var missingId = TenantId.NewId();
        var activeCompany = Guid.NewGuid();
        var inactiveCompany = Guid.NewGuid();
        var missingCompany = Guid.NewGuid();

        StubCompanyDiscoveryService.ConfiguredScopes =
        [
            default, // Invalid empty TenantCompanyScope -> isolated inside try/catch
            new TenantCompanyScope(inactiveId, inactiveCompany),
            new TenantCompanyScope(missingId, missingCompany),
            new TenantCompanyScope(activeId, activeCompany)
        ];

        var failures = new List<(string JobName, TenantCompanyScope Scope, Exception Error)>();
        var services = new ServiceCollection();
        services.AddMultiTenancy<TenantInfo>();
        services.AddMultiPlaneExecutionContext(_ => MultiPlaneExecutionContext.Empty);
        services.AddInMemoryTenantStore(new[]
        {
            new TenantInfo(activeId, "ActiveCorp", isActive: true),
            new TenantInfo(inactiveId, "SuspendedCorp", isActive: false)
        });
        services.AddMultiTenantJobExecutor<StubCompanyDiscoveryService>();
        services.AddScoped<IMultiTenantJobExecutor>(sp => new MultiTenantJobExecutor(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IMultiPlaneContextAccessor>(),
            (jobName, scope, ex) =>
            {
                failures.Add((jobName, scope, ex));
                if (scope.TenantId.IsEmpty)
                {
                    throw new InvalidOperationException("Observer callback fault must be isolated.");
                }
            }));

        // MT-ADV-029: ValidateScopes & ValidateOnBuild must succeed without captive dependency crash
        await using var sp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        // CELL-C-001: Direct TTenant resolution must throw TenantInactiveException for inactive tenant
        using (var inactiveScope = sp.CreateScope())
        {
            var accessor = inactiveScope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
            accessor.TenantContext = new TenantContext<TenantInfo>(new TenantInfo(inactiveId, "SuspendedCorp", isActive: false));
            Action resolveDirect = () => _ = inactiveScope.ServiceProvider.GetRequiredService<TenantInfo>();
            resolveDirect.Should().Throw<TenantInactiveException>();
        }

        using var outerActivity = new Activity("outer-job-trigger").Start();
        using var execScope = sp.CreateScope();
        var executor = execScope.ServiceProvider.GetRequiredService<IMultiTenantJobExecutor>();

        // ExecuteInControlPlaneAsync scrubs any ambient tenant contamination
        using (AmbientTenantContextHolder.SetCurrentScoped(TenantContext.Create(new TenantInfo(activeId, "Leaked"))))
        {
            await executor.ExecuteInControlPlaneAsync("control-sweep", (_, _) =>
            {
                AmbientTenantContextHolder.Current.Should().BeNull();
                return Task.CompletedTask;
            });
            AmbientTenantContextHolder.Current!.RequiredTenant.Id.Should().Be(activeId);
        }

        var executedScopes = new List<TenantId>();
        var succeeded = await executor.ForEachActiveCompanyAsync("billing-run", (scope, scopedProvider, _) =>
        {
            var tenantCtx = scopedProvider.GetRequiredService<ITenantContext>();
            tenantCtx.IsResolved.Should().BeTrue();
            tenantCtx.Source.Should().Be(TenantResolutionSource.BackgroundJob);
            tenantCtx.RequiredTenant.Id.Should().Be(activeId);
            AmbientTenantContextHolder.Current!.RequiredTenant.Id.Should().Be(activeId);

            executedScopes.Add(scope.TenantId);
            return Task.CompletedTask;
        });

        succeeded.Should().Be(1);
        executedScopes.Should().Equal(activeId);
        failures.Should().HaveCount(3);
        Activity.Current.Should().BeSameAs(outerActivity);

        // Null discovery result returns 0 safely instead of NullReferenceException
        var nullServices = new ServiceCollection();
        nullServices.AddMultiTenantJobExecutor<NullReturningDiscoveryService>();
        await using var nullSp = nullServices.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var nullCount = await nullSp.GetRequiredService<IMultiTenantJobExecutor>()
            .ForEachActiveCompanyAsync("empty-run", (_, _, _) => Task.CompletedTask);
        nullCount.Should().Be(0);
    }

    [Fact]
    public async Task MT_ADV_030_And_043_CachedTenantStore_IdempotencyTransientFailureExclusionSizeLimitAndAtomicDualKeyInvalidation()
    {
        var tid = TenantId.NewId();
        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddInMemoryTenantStore(new[] { new TenantInfo(tid, "acme") });
        services.AddCachedTenantStore<TenantInfo>();
        services.AddCachedTenantStore<TenantInfo>();

        using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var untypedStore = sp.GetRequiredService<ITenantStore>();
        var typedStore = sp.GetRequiredService<ITenantStore<TenantInfo>>();
        var lookupStore = sp.GetRequiredService<ITenantLookupStore<TenantInfo>>();
        var untypedLookup = sp.GetRequiredService<ITenantLookupStore>();
        untypedStore.Should().BeOfType<CachedTenantStore<TenantInfo>>();
        typedStore.Should().BeSameAs(untypedStore);
        lookupStore.Should().BeSameAs(untypedStore);
        untypedLookup.Should().BeSameAs(untypedStore);

        var res = await untypedStore.GetTenantAsync(tid);
        res.IsSuccess.Should().BeTrue();

        // GetAllStreamAsync forwards through both typed and untyped interfaces
        var streamedTyped = new List<TenantInfo>();
        await foreach (var t in typedStore.GetAllStreamAsync())
        {
            streamedTyped.Add(t);
        }
        streamedTyped.Should().ContainSingle(t => t.Id == tid);

        var streamedUntyped = new List<ITenantInfo>();
        await foreach (var t in untypedStore.GetAllStreamAsync())
        {
            streamedUntyped.Add(t);
        }
        streamedUntyped.Should().ContainSingle(t => t.Id == tid);

        // Invalid options fail fast with ArgumentOutOfRangeException
        using var rawCache = new MemoryCache(new MemoryCacheOptions());
        var innerSub = Substitute.For<ITenantStore<TenantInfo>, ITenantLookupStore<TenantInfo>>();

        Action zeroExpiration = () => _ = new CachedTenantStore<TenantInfo>(
            innerSub, rawCache, Options.Create(new CachedTenantStoreOptions { AbsoluteExpirationRelativeToNow = TimeSpan.Zero }));
        zeroExpiration.Should().Throw<ArgumentOutOfRangeException>();

        Action zeroNegativeExpiration = () => _ = new CachedTenantStore<TenantInfo>(
            innerSub, rawCache, Options.Create(new CachedTenantStoreOptions { EnableNegativeCaching = true, NegativeCacheExpirationRelativeToNow = TimeSpan.Zero }));
        zeroNegativeExpiration.Should().Throw<ArgumentOutOfRangeException>();

        Action zeroEntrySize = () => _ = new CachedTenantStore<TenantInfo>(
            innerSub, rawCache, Options.Create(new CachedTenantStoreOptions { EntrySize = 0 }));
        zeroEntrySize.Should().Throw<ArgumentOutOfRangeException>();

        // SizeLimit compatibility + transient ErrorType.Failure exclusion + >256 identifier cap + atomic dual-key invalidation
        using var sizedCache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 });
        var cached = new CachedTenantStore<TenantInfo>(
            innerSub,
            sizedCache,
            Options.Create(new CachedTenantStoreOptions
            {
                EnableNegativeCaching = true,
                EntrySize = 1
            }));

        // Oversized >256 char identifier rejected before hitting cache or inner store
        var overlong = new string('x', 257);
        var overlongRes = await cached.GetTenantByIdentifierAsync(overlong);
        overlongRes.IsFailure.Should().BeTrue();
        overlongRes.Error.Code.Should().Be("Tenant.InvalidId");

        // Transient ErrorType.Failure must NOT be negative-cached!
        var transientId = TenantId.NewId();
        var transientCalls = 0;
        innerSub.GetTenantAsync(transientId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                transientCalls++;
                return transientCalls == 1
                    ? Result<TenantInfo>.Failure(Error.Failure("Db.Timeout", "Transient connection timeout"))
                    : Result<TenantInfo>.Success(new TenantInfo(transientId, "Recovered"));
            });

        (await cached.GetTenantAsync(transientId)).IsFailure.Should().BeTrue();
        var recovered = await cached.GetTenantAsync(transientId);
        recovered.IsSuccess.Should().BeTrue("transient ErrorType.Failure must not poison negative cache");
        transientCalls.Should().Be(2);

        // Atomic dual-key invalidation across TenantStore_Ident_* and TenantStore_Id_*
        var v1 = new TenantInfo(tid, "acme", isActive: true);
        var v2 = new TenantInfo(tid, "acme", isActive: false);
        var currentVersion = v1;

        innerSub.GetTenantAsync(tid, Arg.Any<CancellationToken>())
            .Returns(_ => Result<TenantInfo>.Success(currentVersion));
        ((ITenantLookupStore<TenantInfo>)innerSub).GetTenantByIdentifierAsync("acme", Arg.Any<CancellationToken>())
            .Returns(_ => Result<TenantInfo>.Success(currentVersion));

        (await cached.GetTenantByIdentifierAsync("acme")).Value.IsActive.Should().BeTrue();
        (await cached.GetTenantAsync(tid)).Value.IsActive.Should().BeTrue();

        currentVersion = v2;
        cached.Invalidate(tid);

        (await cached.GetTenantByIdentifierAsync("acme")).Value.IsActive.Should().BeFalse("Invalidate(TenantId) must also evict linked identifier cache entries");
        (await cached.GetTenantAsync(tid)).Value.IsActive.Should().BeFalse();

        currentVersion = v1;
        cached.InvalidateByIdentifier("acme");
        cached.InvalidateByIdentifier("   "); // safe no-op
        (await cached.GetTenantAsync(tid)).Value.IsActive.Should().BeTrue("InvalidateByIdentifier must also evict linked TenantId entry");
    }

    [Fact]
    public async Task CELL_D_18_InMemoryTenantStore_EnforcesSeededCapacityUniqueNamesAndGuidPrecedence()
    {
        var id1 = TenantId.NewId();
        var id2 = TenantId.NewId();

        // Seeded constructor enforces maxCapacity
        Action exceedSeeded = () => _ = new InMemoryTenantStore(
            new[] { new TenantInfo(id1, "One"), new TenantInfo(id2, "Two") },
            maxCapacity: 1);
        exceedSeeded.Should().Throw<InvalidOperationException>();

        // Rejects TenantId.Empty
        var store = new InMemoryTenantStore();
        Action addEmpty = () => store.AddOrUpdate(new TenantInfo(TenantId.Empty, "Empty"));
        addEmpty.Should().Throw<ArgumentException>();
        Action tryAddEmpty = () => _ = store.TryAdd(new TenantInfo(TenantId.Empty, "Empty"));
        tryAddEmpty.Should().Throw<ArgumentException>();

        // Rejects duplicate Name (case-insensitive) across distinct TenantIds
        store.AddOrUpdate(new TenantInfo(id1, "Acme"));
        store.TryAdd(new TenantInfo(id2, "acme")).Should().BeFalse();
        Action duplicateUpdate = () => store.AddOrUpdate(new TenantInfo(id2, "ACME"));
        duplicateUpdate.Should().Throw<InvalidOperationException>();

        // Atomic rename removes stale Name index
        store.AddOrUpdate(new TenantInfo(id1, "AcmeRenamed"));
        (await store.GetTenantByIdentifierAsync("Acme")).IsFailure.Should().BeTrue();
        (await store.GetTenantByIdentifierAsync("AcmeRenamed")).Value.Id.Should().Be(id1);

        // GUID precedence over Name spoofing
        store.AddOrUpdate(new TenantInfo(id2, id1.Value.ToString("D")));
        var guidLookup = await store.GetTenantByIdentifierAsync(id1.Value.ToString("D"));
        guidLookup.IsSuccess.Should().BeTrue();
        guidLookup.Value.Id.Should().Be(id1, "canonical TenantId GUID must take precedence over another tenant's Name");
    }

    [Fact]
    public async Task MT_ADV_045_TddRedRefutation_HttpRemoteTenantStore_RejectsPathTraversalAndIdMismatch()
    {
        var requestedId = TenantId.NewId();
        var wrongId = TenantId.NewId();
        var outboundCount = 0;

        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
        {
            Interlocked.Increment(ref outboundCount);
            var json = $"{{\"id\":\"{wrongId}\",\"name\":\"wrong-tenant\",\"isActive\":true}}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }))
        {
            BaseAddress = new Uri("https://catalog.internal")
        };

        var store = new HttpRemoteTenantStore<TenantInfo>(
            client,
            Options.Create(new HttpRemoteTenantStoreOptions { BaseAddress = new Uri("https://catalog.internal") }));

        var mismatchResult = await store.GetTenantAsync(requestedId);
        mismatchResult.IsFailure.Should().BeTrue("mismatched TenantId from remote HTTP 200 payload must be rejected");
        mismatchResult.Error.Code.Should().Be("RemoteStore.IdentityMismatch");

        var nameMismatchResult = await store.GetTenantByIdentifierAsync("expected-slug");
        nameMismatchResult.IsFailure.Should().BeTrue("mismatched Name from remote HTTP 200 payload must be rejected");
        nameMismatchResult.Error.Code.Should().Be("RemoteStore.IdentityMismatch");

        var callsBeforeTraversal = outboundCount;
        foreach (var bad in new[] { ".", "..", "a/b", "a\\b", "acme?admin=1", "acme#frag", "acme%2f..", "acme\0bad", new string('a', 257) })
        {
            var badRes = await store.GetTenantByIdentifierAsync(bad);
            badRes.IsFailure.Should().BeTrue($"malicious identifier '{bad}' must be rejected before outbound call");
            badRes.Error.Code.Should().Be("Tenant.InvalidId");
        }
        outboundCount.Should().Be(callsBeforeTraversal, "no outbound HTTP request may be issued for prohibited identifier characters");

        // Empty "{}" JSON payload (Id == TenantId.Empty) must also fail closed
        using var emptyIdClient = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        }))
        {
            BaseAddress = new Uri("https://catalog.internal")
        };
        var emptyIdStore = new HttpRemoteTenantStore<TenantInfo>(
            emptyIdClient,
            Options.Create(new HttpRemoteTenantStoreOptions()));
        (await emptyIdStore.GetTenantAsync(requestedId)).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task TenantCompanyScope_And_InnerTenantStoreMarker_CoversValueEqualityGuardsAndDisposables()
    {
        var t1 = TenantId.NewId();
        var t2 = TenantId.NewId();
        var c1 = Guid.NewGuid();
        var c2 = Guid.NewGuid();

        Action actEmptyTenant = () => _ = new EricksonLopez.MultiTenancy.Jobs.TenantCompanyScope(TenantId.Empty, c1);
        actEmptyTenant.Should().Throw<ArgumentException>().WithParameterName("tenantId");

        Action actEmptyCompany = () => _ = new EricksonLopez.MultiTenancy.Jobs.TenantCompanyScope(t1, Guid.Empty);
        actEmptyCompany.Should().Throw<ArgumentException>().WithParameterName("companyId");

        var s1 = new EricksonLopez.MultiTenancy.Jobs.TenantCompanyScope(t1, c1);
        var s1Copy = new EricksonLopez.MultiTenancy.Jobs.TenantCompanyScope(t1, c1);
        var sDiffCompany = new EricksonLopez.MultiTenancy.Jobs.TenantCompanyScope(t1, c2);
        var sDiffTenant = new EricksonLopez.MultiTenancy.Jobs.TenantCompanyScope(t2, c1);

        s1.Equals(s1Copy).Should().BeTrue();
        s1.Equals(sDiffCompany).Should().BeFalse();
        s1.Equals(sDiffTenant).Should().BeFalse();
        s1.Equals((object?)s1Copy).Should().BeTrue();
        s1.Equals((object?)null).Should().BeFalse();
        s1.Equals((object?)"other").Should().BeFalse();
        (s1 == s1Copy).Should().BeTrue();
        (s1 != sDiffCompany).Should().BeTrue();
        s1.GetHashCode().Should().Be(s1Copy.GetHashCode());

        // InnerTenantStoreMarker sync & async disposal branches via ServiceProvider
        var syncDisposedCount = 0;
        var asyncDisposedCount = 0;

        var servicesSync = new ServiceCollection();
        servicesSync.AddMemoryCache();
        servicesSync.AddSingleton<ITenantStore<TenantInfo>>(_ => new DisposableStubStore(() => syncDisposedCount++));
        servicesSync.AddCachedTenantStore<TenantInfo>();
        using (var spSync = servicesSync.BuildServiceProvider())
        {
            _ = spSync.GetRequiredService<ITenantStore<TenantInfo>>();
        }
        syncDisposedCount.Should().Be(1);

        var servicesSyncViaAsyncSp = new ServiceCollection();
        servicesSyncViaAsyncSp.AddMemoryCache();
        servicesSyncViaAsyncSp.AddSingleton<ITenantStore<TenantInfo>>(_ => new DisposableStubStore(() => syncDisposedCount++));
        servicesSyncViaAsyncSp.AddCachedTenantStore<TenantInfo>();
        await using (var spSyncAsync = servicesSyncViaAsyncSp.BuildServiceProvider())
        {
            _ = spSyncAsync.GetRequiredService<ITenantStore<TenantInfo>>();
        }
        syncDisposedCount.Should().Be(2);

        var servicesAsync = new ServiceCollection();
        servicesAsync.AddMemoryCache();
        servicesAsync.AddSingleton<ITenantStore<TenantInfo>>(_ => new AsyncDisposableStubStore(() => asyncDisposedCount++));
        servicesAsync.AddCachedTenantStore<TenantInfo>();
        await using (var spAsync = servicesAsync.BuildServiceProvider())
        {
            _ = spAsync.GetRequiredService<ITenantStore<TenantInfo>>();
        }
        asyncDisposedCount.Should().Be(1);

        // AmbientTenantContextHolder internal setter, InMemoryTenantStore edge guards, MultiTenantJobExecutor guards, CachedTenantStore & HttpRemoteTenantStore URI branches
        var holderCtx = TenantContext.Create(new TenantInfo(t1, "holder"), TenantResolutionSource.ExplicitScope);
        var holderSetter = typeof(AmbientTenantContextHolder).GetProperty(nameof(AmbientTenantContextHolder.Current))!.GetSetMethod(nonPublic: true)!;
        holderSetter.Invoke(null, [holderCtx]);
        AmbientTenantContextHolder.Current.Should().BeSameAs(holderCtx);
        holderSetter.Invoke(null, [null]);
        AmbientTenantContextHolder.Current.Should().BeNull();

        var memStore = new InMemoryTenantStore();
        var item = new TenantInfo(t1, "alpha");
        memStore.TryAdd(item).Should().BeTrue();
        memStore.TryAdd(item).Should().BeFalse();
        memStore.TryRemove(TenantId.Empty).Should().BeFalse();
        (await memStore.GetTenantByIdentifierAsync("   ")).IsFailure.Should().BeTrue();
        (await memStore.GetTenantByIdentifierAsync(new string('z', 80))).IsFailure.Should().BeTrue();
        (await ((ITenantLookupStore)memStore).GetTenantByIdentifierAsync("   ")).IsFailure.Should().BeTrue();
        memStore.TryRemove(t1).Should().BeTrue();

        var markerType = typeof(InMemoryTenantStore).Assembly.GetType("EricksonLopez.MultiTenancy.Stores.InnerTenantStoreMarker`1")!.MakeGenericType(typeof(TenantInfo));
        Action actNullMarker = () => Activator.CreateInstance(markerType, null, true);
        actNullMarker.Should().Throw<System.Reflection.TargetInvocationException>().WithInnerException<ArgumentNullException>();

        var jobServices = new ServiceCollection();
        jobServices.AddMultiTenancy();
        await using var jobSp = jobServices.BuildServiceProvider();
        var isf = jobSp.GetRequiredService<IServiceScopeFactory>();
        var mpAccessor = new AmbientMultiPlaneContextAccessor();
        Assert.Throws<ArgumentNullException>(() => new EricksonLopez.MultiTenancy.Jobs.MultiTenantJobExecutor(null!, mpAccessor));
        Assert.Throws<ArgumentNullException>(() => new EricksonLopez.MultiTenancy.Jobs.MultiTenantJobExecutor(isf, null!));
        var jobExec = new EricksonLopez.MultiTenancy.Jobs.MultiTenantJobExecutor(isf, mpAccessor);
        await Assert.ThrowsAsync<ArgumentException>(() => jobExec.ExecuteInControlPlaneAsync("   ", (_, _) => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentException>(() => jobExec.ForEachActiveCompanyAsync("   ", (_, _, _) => Task.CompletedTask));

        // CachedTenantStore InvalidateByIdentifier(guidString) + EntrySize = null
        using var mc = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        var innerMem = new InMemoryTenantStore();
        innerMem.AddOrUpdate(item);
        var cachedNoSize = new EricksonLopez.MultiTenancy.Stores.CachedTenantStore<TenantInfo>(
            innerMem,
            mc,
            Options.Create(new EricksonLopez.MultiTenancy.Stores.CachedTenantStoreOptions { EntrySize = null }));
        (await cachedNoSize.GetTenantAsync(t1)).IsSuccess.Should().BeTrue();
        cachedNoSize.InvalidateByIdentifier(t1.Value.ToString("D"));

        // HttpRemoteTenantStore client without BaseAddress + options BaseAddress (http rejected in ctor and post-ctor mutation when RequireHttps=true, https accepted)
        using var bareClient = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        Assert.Throws<ArgumentException>(() => new HttpRemoteTenantStore<TenantInfo>(
            bareClient,
            Options.Create(new HttpRemoteTenantStoreOptions { BaseAddress = new Uri("http://insecure.catalog.local"), RequireHttps = true })));

        var mutableRemoteOpts = new HttpRemoteTenantStoreOptions { RequireHttps = true };
        var postMutatedRemote = new HttpRemoteTenantStore<TenantInfo>(bareClient, Options.Create(mutableRemoteOpts));
        mutableRemoteOpts.BaseAddress = new Uri("http://insecure.catalog.local");
        (await postMutatedRemote.GetTenantAsync(t1)).IsFailure.Should().BeTrue();

        var secureOptsRemote = new HttpRemoteTenantStore<TenantInfo>(
            bareClient,
            Options.Create(new HttpRemoteTenantStoreOptions { BaseAddress = new Uri("https://secure.catalog.local"), RequireHttps = true }));
        (await secureOptsRemote.GetTenantAsync(t1)).IsFailure.Should().BeTrue();
    }

    private sealed class DisposableStubStore(Action onDispose) : ITenantStore<TenantInfo>, IDisposable
    {
        public Task<EricksonLopez.Result.Result<TenantInfo>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(EricksonLopez.Result.Result.Failure<TenantInfo>(TenantErrors.NotFound(tenantId)));

        public void Dispose() => onDispose();

        Task<Result<ITenantInfo>> ITenantStore.GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }
    }

    private sealed class AsyncDisposableStubStore(Action onDisposeAsync) : ITenantStore<TenantInfo>, IAsyncDisposable
    {
        public Task<EricksonLopez.Result.Result<TenantInfo>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(EricksonLopez.Result.Result.Failure<TenantInfo>(TenantErrors.NotFound(tenantId)));

        public ValueTask DisposeAsync()
        {
            onDisposeAsync();
            return ValueTask.CompletedTask;
        }

        Task<Result<ITenantInfo>> ITenantStore.GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }
    }
}
