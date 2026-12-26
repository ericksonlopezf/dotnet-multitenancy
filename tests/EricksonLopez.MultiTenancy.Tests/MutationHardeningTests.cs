// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.HealthChecks;
using EricksonLopez.MultiTenancy.Jobs;
using EricksonLopez.MultiTenancy.Stores;
using EricksonLopez.Result;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MutationHardeningTests
{
    private sealed record WitnessTenant(TenantId Id, string Name) : TenantInfo(Id, Name, isActive: true);

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = (req, _) => Task.FromResult(responder(req));
        }

        public StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastRequestUri = request.RequestUri;
            return _responder(request, cancellationToken);
        }
    }

    private sealed class NonLookupDisposableStore : ITenantStore<TenantInfo>, IDisposable
    {
        public int DisposeCount { get; private set; }

        public Task<Result<TenantInfo>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<TenantInfo>.Failure(TenantErrors.NotFound(tenantId)));

        async Task<Result<ITenantInfo>> ITenantStore.GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
        {
            var res = await GetTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
            return res.IsSuccess ? Result<ITenantInfo>.Success(res.Value) : Result<ITenantInfo>.Failure(res.Error);
        }

        public void Dispose() => DisposeCount++;
    }

    private sealed class StubDiscoveryService : ITenantCompanyDiscoveryService
    {
        public static IReadOnlyList<TenantCompanyScope> NextScopes { get; set; } = [];

        public Task<IReadOnlyList<TenantCompanyScope>> GetActiveCompaniesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(NextScopes);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<object> TenantRef, WeakReference<object> PlaneRef) CreateAndDisposeSingleFlowScopes(IMultiPlaneContextAccessor mpAccessor)
    {
        var witness = new WitnessTenant(TenantId.NewId(), "witness");
        var ctx1 = TenantContext.Create(witness);
        var ctx2 = TenantContext.Create(new WitnessTenant(TenantId.NewId(), "inner"));

        // Out-of-order + double dispose on the SAME execution flow MUST prune _head.Value to null so witness is unrooted!
        var s1 = AmbientTenantContextHolder.SetCurrentScoped(ctx1);
        var s2 = AmbientTenantContextHolder.SetCurrentScoped(ctx2);
        s1.Dispose();
        s2.Dispose();
        s2.Dispose();

        var mp1 = MultiPlaneExecutionContext.ForHoldingCompany(TenantId.NewId(), Guid.NewGuid());
        var mp2 = MultiPlaneExecutionContext.ForControlPlane();
        var m1 = mpAccessor.BeginScope(mp1);
        var m2 = mpAccessor.BeginScope(mp2);
        m1.Dispose();
        m2.Dispose();
        m2.Dispose();

        return (new WeakReference<object>(witness), new WeakReference<object>(mp1));
    }

    [Fact]
    public void AmbientPruneDisposedHead_ReleasesFinalScopeFromAsyncLocalOnSameExecutionFlow()
    {
        var mpAccessor = new AmbientMultiPlaneContextAccessor();
        var (tenantRef, planeRef) = CreateAndDisposeSingleFlowScopes(mpAccessor);

        for (var i = 0; i < 3; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        tenantRef.TryGetTarget(out _).Should().BeFalse("PruneDisposedHead must clear _head.Value when the active scope chain disposes");
        planeRef.TryGetTarget(out _).Should().BeFalse("PruneDisposedHead must clear AmbientHead.Value when the active MultiPlaneContextScope chain disposes");
    }

    [Fact]
    public async Task HealthChecks_InMemoryStore_CachedStore_And_HttpRemoteStore_Boundaries_KillAllMutants()
    {
        var tidA = TenantId.NewId();
        var tidB = TenantId.NewId();

        // 1. MultiTenancyHealthCheckExtensions idempotency, coexist with non-HealthCheck descriptors, and factory fallback without DI registration
        var hcServices = new ServiceCollection();
        hcServices.AddSingleton("unrelated-service");
        hcServices.AddMultiTenancyHealthCheck(opts => opts.IncludeDiagnosticData = false);
        hcServices.AddMultiTenancyHealthCheck();
        hcServices.Count(d => d.ServiceType == typeof(HealthCheckRegistration)).Should().Be(1);

        using (var spWithHc = hcServices.BuildServiceProvider())
        {
            spWithHc.GetRequiredService<MultiTenancyHealthCheck>().Should().NotBeNull();
            var reg = spWithHc.GetRequiredService<HealthCheckRegistration>();
            reg.Name.Should().Be("multitenancy");
            reg.Factory(spWithHc).Should().BeOfType<MultiTenancyHealthCheck>();
        }

        // Factory fallback when MultiTenancyHealthCheck was NOT registered in DI
        using (var bareSp = new ServiceCollection().BuildServiceProvider())
        {
            var standaloneReg = MultiTenancyHealthCheckExtensions.CreateHealthCheckRegistration("custom-mt");
            standaloneReg.Name.Should().Be("custom-mt");
            standaloneReg.Factory(bareSp).Should().BeOfType<MultiTenancyHealthCheck>();
        }

        // 2. InMemoryTenantStore: empty ID messages, duplicate name message, capacity message, rename cleanup, TWO nameless tenants TryAdd, TryRemove name cleanup
        var store = new InMemoryTenantStore<TenantInfo>(maxCapacity: 3);
        ((Action)(() => store.AddOrUpdate(new TenantInfo(TenantId.Empty, "x"))))
            .Should().Throw<ArgumentException>().WithMessage("*Tenant identifier cannot be empty*");
        ((Action)(() => store.TryAdd(new TenantInfo(TenantId.Empty, "x"))))
            .Should().Throw<ArgumentException>().WithMessage("*Tenant identifier cannot be empty*");

        store.AddOrUpdate(new TenantInfo(tidA, "old-slug"));
        store.AddOrUpdate(new TenantInfo(tidA, "new-slug"));
        ((Action)(() => store.AddOrUpdate(new TenantInfo(TenantId.NewId(), "new-slug"))))
            .Should().Throw<InvalidOperationException>().WithMessage("A tenant with name 'new-slug' is already registered under a different TenantId.");
        (await store.GetTenantByIdentifierAsync("old-slug")).IsFailure.Should().BeTrue("old name must be removed when tenant is updated");
        (await store.GetTenantByIdentifierAsync("new-slug")).Value.Id.Should().Be(tidA);

        // TWO nameless tenants ("   " and "") must BOTH succeed in TryAdd without colliding on ByName[""]
        var tidNameless2 = TenantId.NewId();
        store.TryAdd(new TenantInfo(tidB, "   ")).Should().BeTrue();
        store.TryAdd(new TenantInfo(tidNameless2, string.Empty)).Should().BeTrue();
        ((Action)(() => store.AddOrUpdate(new TenantInfo(TenantId.NewId(), "overflow"))))
            .Should().Throw<InvalidOperationException>().WithMessage("*Maximum tenant store capacity of 3 exceeded*");

        store.TryRemove(tidNameless2).Should().BeTrue();
        store.TryRemove(tidB).Should().BeTrue();
        store.TryRemove(tidA).Should().BeTrue();
        (await store.GetTenantByIdentifierAsync("new-slug")).IsFailure.Should().BeTrue();
        // Re-adding a brand-new TenantId with the removed name "new-slug" MUST succeed (kills nextByName.Remove removal mutant!)
        store.TryAdd(new TenantInfo(TenantId.NewId(), "new-slug")).Should().BeTrue();

        var id64 = new string('k', 64);
        var miss64 = await store.GetTenantByIdentifierAsync(id64);
        miss64.Error.Description.Should().Be($"Tenant with identifier '{id64}' was not found.");

        var id65 = new string('k', 65);
        var miss65 = await store.GetTenantByIdentifierAsync(id65);
        miss65.Error.Description.Should().Be($"Tenant with identifier '{new string('k', 61)}...' was not found.");

        (await store.GetTenantByIdentifierAsync("   ")).Error.Code.Should().Be("Tenant.InvalidId");

        // 3. CachedTenantStore & CachedTenantStoreExtensions: constructor validation messages, negative caching NotFound vs Failure, 256/257 boundaries, D/N negative invalidation, lock-free fast path
        using var memCache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 });
        var innerMock = Substitute.For<ITenantStore<TenantInfo>, ITenantLookupStore<TenantInfo>>();

        ((Action)(() => _ = new CachedTenantStore<TenantInfo>(
            innerMock,
            memCache,
            Options.Create(new CachedTenantStoreOptions { AbsoluteExpirationRelativeToNow = TimeSpan.Zero }))))
            .Should().Throw<ArgumentOutOfRangeException>().WithMessage("*AbsoluteExpirationRelativeToNow*");

        ((Action)(() => _ = new CachedTenantStore<TenantInfo>(
            innerMock,
            memCache,
            Options.Create(new CachedTenantStoreOptions { NegativeCacheExpirationRelativeToNow = TimeSpan.Zero }))))
            .Should().Throw<ArgumentOutOfRangeException>().WithMessage("*NegativeCacheExpirationRelativeToNow*");

        ((Action)(() => _ = new CachedTenantStore<TenantInfo>(
            innerMock,
            memCache,
            Options.Create(new CachedTenantStoreOptions { EntrySize = 0 }))))
            .Should().Throw<ArgumentOutOfRangeException>().WithMessage("*EntrySize*");

        var cached = new CachedTenantStore<TenantInfo>(
            innerMock,
            memCache,
            Options.Create(new CachedTenantStoreOptions { EnableNegativeCaching = false, EntrySize = 1 }));

        // When EnableNegativeCaching == false, NotFound MUST NOT be cached on BOTH GetTenantAsync AND GetTenantByIdentifierAsync!
        innerMock.GetTenantAsync(tidA, Arg.Any<CancellationToken>())
            .Returns(Result<TenantInfo>.Failure(TenantErrors.NotFound(tidA)));
        await cached.GetTenantAsync(tidA);
        await cached.GetTenantAsync(tidA);
        await innerMock.Received(2).GetTenantAsync(tidA, Arg.Any<CancellationToken>());

        ((ITenantLookupStore<TenantInfo>)innerMock).GetTenantByIdentifierAsync("missing-no-neg", Arg.Any<CancellationToken>())
            .Returns(Result<TenantInfo>.Failure(TenantErrors.NotFound(tidA)));
        await cached.GetTenantByIdentifierAsync("missing-no-neg");
        await cached.GetTenantByIdentifierAsync("missing-no-neg");
        await ((ITenantLookupStore<TenantInfo>)innerMock).Received(2).GetTenantByIdentifierAsync("missing-no-neg", Arg.Any<CancellationToken>());

        // Identifier boundary 256 vs 257 & InvalidateByIdentifier on whitespace, 256, 257, GUID, and slug
        var slug256 = new string('s', 256);
        var slug257 = new string('s', 257);
        ((ITenantLookupStore<TenantInfo>)innerMock).GetTenantByIdentifierAsync(slug256, Arg.Any<CancellationToken>())
            .Returns(Result<TenantInfo>.Success(new TenantInfo(tidB, slug256)));

        await cached.GetTenantByIdentifierAsync(slug256);
        await cached.GetTenantByIdentifierAsync(slug256);

        // Warm cache HIT with pre-canceled CancellationToken MUST return immediately from lock-free fast-path without hitting keyLock.WaitAsync!
        using (var warmHitCts = new CancellationTokenSource())
        {
            warmHitCts.Cancel();
            (await cached.GetTenantAsync(tidB, warmHitCts.Token)).IsSuccess.Should().BeTrue();
            (await cached.GetTenantByIdentifierAsync(slug256, warmHitCts.Token)).IsSuccess.Should().BeTrue();
        }

        (await cached.GetTenantByIdentifierAsync(slug257)).Error.Code.Should().Be("Tenant.InvalidId");
        await ((ITenantLookupStore<TenantInfo>)innerMock).Received(1).GetTenantByIdentifierAsync(slug256, Arg.Any<CancellationToken>());

        cached.InvalidateByIdentifier("   ");
        cached.InvalidateByIdentifier(slug257);
        await cached.GetTenantByIdentifierAsync(slug256);
        await ((ITenantLookupStore<TenantInfo>)innerMock).Received(1).GetTenantByIdentifierAsync(slug256, Arg.Any<CancellationToken>());

        cached.InvalidateByIdentifier(slug256);
        await cached.GetTenantByIdentifierAsync(slug256);
        await ((ITenantLookupStore<TenantInfo>)innerMock).Received(2).GetTenantByIdentifierAsync(slug256, Arg.Any<CancellationToken>());

        // Negative caching D & N GUID eviction via Invalidate(TenantId) + NegativeCacheExpirationRelativeToNow expiry
        var negTid = TenantId.NewId();
        var negMock = Substitute.For<ITenantStore<TenantInfo>, ITenantLookupStore<TenantInfo>>();
        negMock.GetTenantAsync(negTid, Arg.Any<CancellationToken>())
            .Returns(Result<TenantInfo>.Failure(TenantErrors.NotFound(negTid)));
        ((ITenantLookupStore<TenantInfo>)negMock).GetTenantByIdentifierAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<TenantInfo>.Failure(TenantErrors.NotFound(negTid)));
        var negCached = new CachedTenantStore<TenantInfo>(
            negMock,
            memCache,
            Options.Create(new CachedTenantStoreOptions
            {
                EnableNegativeCaching = true,
                NegativeCacheExpirationRelativeToNow = TimeSpan.FromMilliseconds(25),
                EntrySize = 1
            }));
        await negCached.GetTenantAsync(negTid);
        await negCached.GetTenantByIdentifierAsync(negTid.Value.ToString("D"));
        await negCached.GetTenantByIdentifierAsync(negTid.Value.ToString("N"));
        // Immediate calls hit negative cache
        await negCached.GetTenantAsync(negTid);
        await negCached.GetTenantByIdentifierAsync(negTid.Value.ToString("D"));
        await negCached.GetTenantByIdentifierAsync(negTid.Value.ToString("N"));
        await negMock.Received(1).GetTenantAsync(negTid, Arg.Any<CancellationToken>());
        await ((ITenantLookupStore<TenantInfo>)negMock).Received(1).GetTenantByIdentifierAsync(negTid.Value.ToString("D"), Arg.Any<CancellationToken>());
        await ((ITenantLookupStore<TenantInfo>)negMock).Received(1).GetTenantByIdentifierAsync(negTid.Value.ToString("N"), Arg.Any<CancellationToken>());

        // Invalidate(negTid) MUST evict Id, D-format identifier, AND N-format identifier negative entries!
        negCached.Invalidate(negTid);
        await negCached.GetTenantAsync(negTid);
        await negCached.GetTenantByIdentifierAsync(negTid.Value.ToString("D"));
        await negCached.GetTenantByIdentifierAsync(negTid.Value.ToString("N"));
        await negMock.Received(2).GetTenantAsync(negTid, Arg.Any<CancellationToken>());
        await ((ITenantLookupStore<TenantInfo>)negMock).Received(2).GetTenantByIdentifierAsync(negTid.Value.ToString("D"), Arg.Any<CancellationToken>());
        await ((ITenantLookupStore<TenantInfo>)negMock).Received(2).GetTenantByIdentifierAsync(negTid.Value.ToString("N"), Arg.Any<CancellationToken>());

        // Wait past 25ms NegativeCacheExpirationRelativeToNow to prove negative entry options carry TTL
        await Task.Delay(50);
        await negCached.GetTenantAsync(negTid);
        await negMock.Received(3).GetTenantAsync(negTid, Arg.Any<CancellationToken>());

        // InvalidateByIdentifier with unlinked slug removes slug key even when _identifierToTenantId has no link
        ((ITenantLookupStore<TenantInfo>)negMock).GetTenantByIdentifierAsync("unlinked-neg-slug", Arg.Any<CancellationToken>())
            .Returns(Result<TenantInfo>.Failure(TenantErrors.NotFound(negTid)));
        var longNegCached = new CachedTenantStore<TenantInfo>(
            negMock,
            memCache,
            Options.Create(new CachedTenantStoreOptions { EnableNegativeCaching = true, NegativeCacheExpirationRelativeToNow = TimeSpan.FromMinutes(5), EntrySize = 1 }));
        await longNegCached.GetTenantByIdentifierAsync("unlinked-neg-slug");
        longNegCached.InvalidateByIdentifier("unlinked-neg-slug");
        await longNegCached.GetTenantByIdentifierAsync("unlinked-neg-slug");
        await ((ITenantLookupStore<TenantInfo>)negMock).Received(2).GetTenantByIdentifierAsync("unlinked-neg-slug", Arg.Any<CancellationToken>());

        // InvalidateByIdentifier with GUID string delegates to Invalidate(TenantId)
        var tidC = TenantId.NewId();
        innerMock.GetTenantAsync(tidC, Arg.Any<CancellationToken>())
            .Returns(Result<TenantInfo>.Success(new TenantInfo(tidC, "globex")));
        await cached.GetTenantAsync(tidC);
        cached.InvalidateByIdentifier(tidC.ToString());
        await cached.GetTenantAsync(tidC);
        await innerMock.Received(2).GetTenantAsync(tidC, Arg.Any<CancellationToken>());

        // CachedTenantStoreExtensions: i == 0 removal, ImplementationInstance & ImplementationType disposeInner=false, store without ITenantLookupStore
        var firstIdxServices = new ServiceCollection();
        var disposableInstance = new NonLookupDisposableStore();
        firstIdxServices.AddSingleton<ITenantStore<TenantInfo>>(disposableInstance); // index 0!
        firstIdxServices.AddMemoryCache();
        firstIdxServices.AddKeyedSingleton<ITenantLookupStore<TenantInfo>>("k", new InMemoryTenantStore<TenantInfo>());
        firstIdxServices.AddKeyedSingleton<ITenantLookupStore>("k", new InMemoryTenantStore<TenantInfo>());
        firstIdxServices.AddCachedTenantStore<TenantInfo>(o => o.EntrySize = 2);
        firstIdxServices.Count(d => !d.IsKeyedService && d.ServiceType == typeof(ITenantStore<TenantInfo>)).Should().Be(1);
        firstIdxServices.Any(d => !d.IsKeyedService && d.ServiceType == typeof(ITenantLookupStore<TenantInfo>)).Should().BeFalse();
        firstIdxServices.Any(d => !d.IsKeyedService && d.ServiceType == typeof(ITenantLookupStore)).Should().BeFalse();
        await using (var instSp = firstIdxServices.BuildServiceProvider())
        {
            _ = instSp.GetRequiredService<ITenantStore<TenantInfo>>();
        }
        disposableInstance.DisposeCount.Should().Be(0, "externally owned ImplementationInstance must not be disposed by InnerTenantStoreMarker");

        var implTypeServices = new ServiceCollection();
        implTypeServices.AddScoped<ITenantStore<TenantInfo>, NonLookupDisposableStore>();
        implTypeServices.AddMemoryCache();
        implTypeServices.AddCachedTenantStore<TenantInfo>();
        NonLookupDisposableStore resolvedInnerType;
        await using (var typeSp = implTypeServices.BuildServiceProvider())
        {
            await using (var sc = typeSp.CreateAsyncScope())
            {
                _ = sc.ServiceProvider.GetRequiredService<ITenantStore<TenantInfo>>();
                resolvedInnerType = sc.ServiceProvider.GetRequiredService<NonLookupDisposableStore>();
            }
            resolvedInnerType.DisposeCount.Should().Be(1, "DI container owns ImplementationType disposal once, not twice");
        }

        // CachedTenantStoreExtensions with keyed services and re-decoration
        var csServices = new ServiceCollection();
        csServices.AddMemoryCache();
        csServices.AddInMemoryTenantStore<TenantInfo>([new TenantInfo(tidA, "a")]);
        csServices.AddKeyedSingleton<ITenantStore<TenantInfo>>("k", new InMemoryTenantStore<TenantInfo>());
        csServices.AddKeyedSingleton<ITenantLookupStore<TenantInfo>>("k", new InMemoryTenantStore<TenantInfo>());
        csServices.AddKeyedSingleton<ITenantLookupStore>("k", new InMemoryTenantStore<TenantInfo>());
        csServices.AddCachedTenantStore<TenantInfo>();
        csServices.AddInMemoryTenantStore<TenantInfo>([new TenantInfo(tidB, "b")]);
        csServices.AddCachedTenantStore<TenantInfo>();
        csServices.Count(d => !d.IsKeyedService && d.ServiceType == typeof(CachedTenantStore<TenantInfo>)).Should().Be(1);
        csServices.Count(d => !d.IsKeyedService && d.ServiceType == typeof(ITenantStore)).Should().Be(1);
        csServices.Count(d => !d.IsKeyedService && d.ServiceType == typeof(ITenantLookupStore)).Should().Be(1);
        csServices.Count(d => !d.IsKeyedService && d.ServiceType == typeof(ITenantLookupStore<TenantInfo>)).Should().Be(1);

        // 4. HttpRemoteTenantStore: BaseAddress on options vs HttpClient, shared default client via DI, timeout, custom TTenant JsonTypeInfo
        ((Action)(() => _ = new HttpRemoteTenantStore<TenantInfo>(
            new HttpClient(),
            Options.Create(new HttpRemoteTenantStoreOptions { BaseAddress = new Uri("/relative", UriKind.Relative) }))))
            .Should().Throw<ArgumentException>().WithMessage("*BaseAddress must be an absolute URI*");

        ((Action)(() => _ = new HttpRemoteTenantStore<TenantInfo>(
            new HttpClient(),
            Options.Create(new HttpRemoteTenantStoreOptions { BaseAddress = new Uri("http://remote.example.com"), RequireHttps = true }))))
            .Should().Throw<ArgumentException>().WithMessage("*Remote tenant store BaseAddress must use HTTPS*");

        var handlerWithClientBase = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"id\":\"{tidA}\",\"name\":\"acme\",\"isActive\":true}}", Encoding.UTF8, "application/json")
        });
        var clientWithBase = new HttpClient(handlerWithClientBase) { BaseAddress = new Uri("https://client-wins.example.com/") };
        var remote1 = new HttpRemoteTenantStore<TenantInfo>(
            clientWithBase,
            Options.Create(new HttpRemoteTenantStoreOptions
            {
                BaseAddress = new Uri("https://options-loses.example.com/"),
                EndpointTemplate = "api/tenants/{0}"
            }));
        var r1 = await remote1.GetTenantAsync(tidA);
        r1.IsSuccess.Should().BeTrue();
        handlerWithClientBase.LastRequestUri!.Host.Should().Be("client-wins.example.com");
        // Public constructor mutates HttpClient.BaseAddress when null
        var clientMutated = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        _ = new HttpRemoteTenantStore<TenantInfo>(
            clientMutated,
            Options.Create(new HttpRemoteTenantStoreOptions { BaseAddress = new Uri("https://copied.example.com/") }));
        clientMutated.BaseAddress.Should().Be(new Uri("https://copied.example.com/"));

        // DI AddHttpRemoteTenantStore uses shared default HttpClient WITHOUT mutating shared HttpClient.BaseAddress!
        var diHttpServices = new ServiceCollection();
        diHttpServices.AddHttpRemoteTenantStore<TenantInfo>(o =>
        {
            o.BaseAddress = new Uri("https://127.0.0.1:1/");
            o.Timeout = TimeSpan.FromMilliseconds(25);
        });
        using (var spHttp1 = diHttpServices.BuildServiceProvider())
        {
            var diStore1 = spHttp1.GetRequiredService<ITenantLookupStore<TenantInfo>>();
            (await diStore1.GetTenantByIdentifierAsync("acme")).IsFailure.Should().BeTrue();
        }
        var tenantJsonTypeInfo = (JsonTypeInfo<TenantInfo>)new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        }.GetTypeInfo(typeof(TenantInfo));
        var witnessJsonTypeInfo = (JsonTypeInfo<WitnessTenant>)new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        }.GetTypeInfo(typeof(WitnessTenant));
        var diHttpServices2 = new ServiceCollection();
        diHttpServices2.AddHttpRemoteTenantStore<WitnessTenant>(
            witnessJsonTypeInfo,
            o =>
            {
                o.BaseAddress = new Uri("https://127.0.0.1:2/");
                o.Timeout = TimeSpan.FromMilliseconds(25);
            });
        using (var spHttp2 = diHttpServices2.BuildServiceProvider())
        {
            var diStore2 = spHttp2.GetRequiredService<ITenantStore<WitnessTenant>>();
            (await diStore2.GetTenantAsync(tidA)).IsFailure.Should().BeTrue();
        }
        var witnessHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"id\":\"{tidA}\",\"name\":\"acme\"}}", Encoding.UTF8, "application/json")
        });
        var customWitnessStore = new HttpRemoteTenantStore<WitnessTenant>(
            new HttpClient(witnessHandler) { BaseAddress = new Uri("https://witness.example.com/") },
            Options.Create(new HttpRemoteTenantStoreOptions()),
            witnessJsonTypeInfo);
        (await customWitnessStore.GetTenantAsync(tidA)).IsSuccess.Should().BeTrue();

        // Timeout enforcement on GetTenantByIdentifierAsync (returns valid 200 OK JSON after 200ms so bypassing 25ms timeoutCts would SUCCEED!)
        var slowHandler = new StubHttpHandler(async (_, ct) =>
        {
            await Task.Delay(200, ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"id\":\"{tidA}\",\"name\":\"acme\",\"isActive\":true}}", Encoding.UTF8, "application/json")
            };
        });
        var slowStore = new HttpRemoteTenantStore<TenantInfo>(
            new HttpClient(slowHandler) { BaseAddress = new Uri("https://slow.example.com/") },
            Options.Create(new HttpRemoteTenantStoreOptions { Timeout = TimeSpan.FromMilliseconds(25) }));
        var timeoutRes = await slowStore.GetTenantByIdentifierAsync("acme");
        timeoutRes.IsFailure.Should().BeTrue();
        timeoutRes.Error.Code.Should().Be("RemoteStore.Unavailable");

        // Client without BaseAddress uses options.BaseAddress
        var handlerNoClientBase = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var sharedClient = new HttpClient(handlerNoClientBase);
        var remoteShared = new HttpRemoteTenantStore<TenantInfo>(
            sharedClient,
            Options.Create(new HttpRemoteTenantStoreOptions
            {
                BaseAddress = new Uri("https://catalog.example.com/"),
                IdentifierEndpointTemplate = "v1/tenants/{0}"
            }));
        (await remoteShared.GetTenantByIdentifierAsync(new string('a', 256))).Error.Code.Should().Be("Tenant.NotFound");
        handlerNoClientBase.LastRequestUri!.AbsoluteUri.Should().StartWith("https://catalog.example.com/v1/tenants/");
        (await remoteShared.GetTenantByIdentifierAsync(new string('a', 257))).Error.Code.Should().Be("Tenant.InvalidId");

        // Absolute EndpointTemplate with insecure HTTP fails closed in TryBuildRequestUri
        var absInsecureClient = new HttpClient(handlerNoClientBase);
        var absInsecureStore = new HttpRemoteTenantStore<TenantInfo>(
            absInsecureClient,
            Options.Create(new HttpRemoteTenantStoreOptions
            {
                IdentifierEndpointTemplate = "http://insecure.example.com/tenants/{0}",
                RequireHttps = true
            }));
        (await absInsecureStore.GetTenantByIdentifierAsync("acme")).Error.Code.Should().Be("RemoteStore.InsecureTransport");
    }

    [Fact]
    public async Task MultiTenantJobExecutor_ServiceCollection_MultiPlaneContext_And_AdminGuards_KillAllMutants()
    {
        var tid1 = TenantId.NewId();
        var tid2 = TenantId.NewId();
        var cid1 = Guid.NewGuid();
        var cid2 = Guid.NewGuid();

        // 1. PlatformAdminContext, TenantCompanyScope, MultiPlaneExecutionContext exact messages, Unauthenticated, and correlationId precedence
        ((Action)(() => _ = new PlatformAdminContext(isPlatformAdmin: true, auditReason: "   ")))
            .Should().Throw<ArgumentException>().WithMessage("An explicit non-empty audit reason is required when activating platform administrator privileges.*");
        ((Action)(() => _ = new TenantCompanyScope(TenantId.Empty, cid1)))
            .Should().Throw<ArgumentException>().WithMessage("TenantId cannot be empty.*");
        ((Action)(() => _ = new TenantCompanyScope(tid1, Guid.Empty)))
            .Should().Throw<ArgumentException>().WithMessage("CompanyId cannot be empty.*");

        MultiPlaneExecutionContext.Unauthenticated("corr-u").IsBackgroundExecution.Should().BeFalse();
        MultiPlaneExecutionContext.Unauthenticated("   ").Should().BeSameAs(MultiPlaneExecutionContext.Empty);

        ((Action)(() => _ = MultiPlaneExecutionContext.ForTenant(TenantId.Empty)))
            .Should().Throw<ArgumentException>().WithMessage("Tenant plane execution context requires a non-empty TenantId.*");
        ((Action)(() => _ = MultiPlaneExecutionContext.ForHoldingCompany(TenantId.Empty, cid1)))
            .Should().Throw<ArgumentException>().WithMessage("Holding execution context requires a non-empty TenantId.*");
        ((Action)(() => _ = MultiPlaneExecutionContext.ForHoldingCompany(tid1, Guid.Empty)))
            .Should().Throw<ArgumentException>().WithMessage("Holding execution context requires a non-empty CompanyId.*");
        ((Action)(() => _ = MultiPlaneExecutionContext.ForM2M(TenantId.Empty, cid1)))
            .Should().Throw<ArgumentException>().WithMessage("M2M plane execution context requires a non-empty TenantId.*");
        ((Action)(() => _ = MultiPlaneExecutionContext.ForM2M(tid1, Guid.Empty)))
            .Should().Throw<ArgumentException>().WithMessage("M2M plane execution context requires a non-empty ServicePrincipalId.*");

        var explicitCorrTenant = MultiPlaneExecutionContext.ForTenant(tid1, correlationId: "custom-t-1", isBackgroundExecution: true);
        explicitCorrTenant.CorrelationId.Should().Be("custom-t-1");
        var explicitCorrHold = MultiPlaneExecutionContext.ForHoldingCompany(tid1, cid1, correlationId: "custom-corr-1", isBackgroundExecution: true);
        explicitCorrHold.CorrelationId.Should().Be("custom-corr-1");
        var explicitCorrM2m = MultiPlaneExecutionContext.ForM2M(tid1, cid1, correlationId: "custom-m2m-1", isBackgroundExecution: true);
        explicitCorrM2m.CorrelationId.Should().Be("custom-m2m-1");
        var explicitCorrCtrl = MultiPlaneExecutionContext.ForControlPlane(correlationId: "custom-ctrl-1", isBackgroundExecution: true);
        explicitCorrCtrl.CorrelationId.Should().Be("custom-ctrl-1");
        Guid.TryParseExact(MultiPlaneExecutionContext.ForBootstrap().CorrelationId, "D", out _).Should().BeTrue();

        // AmbientTenantContextHolder.Current internal setter null clears head
        var currentProp = typeof(AmbientTenantContextHolder).GetProperty(nameof(AmbientTenantContextHolder.Current))!;
        currentProp.SetValue(null, TenantContext.Create(new TenantInfo(tid1, "t1")));
        AmbientTenantContextHolder.Current.Should().NotBeNull();
        currentProp.SetValue(null, null);
        AmbientTenantContextHolder.Current.Should().BeNull();

        // 2. ServiceCollectionExtensions null guards (exact ParamName == "services") + Keyed Singleton BEFORE Scoped IMultiPlaneContextAccessor
        var dummyJsonTypeInfo = (JsonTypeInfo<TenantInfo>)new JsonSerializerOptions { TypeInfoResolver = new DefaultJsonTypeInfoResolver() }.GetTypeInfo(typeof(TenantInfo));
        ((Action)(() => ((IServiceCollection)null!).AddMultiPlaneExecutionContext())).Should().Throw<ArgumentNullException>().WithParameterName("services");
        ((Action)(() => ((IServiceCollection)null!).AddMultiTenantJobExecutor<StubDiscoveryService>())).Should().Throw<ArgumentNullException>().WithParameterName("services");
        ((Action)(() => ((IServiceCollection)null!).AddInMemoryTenantStore<TenantInfo>([new TenantInfo(tid1, "t1")]))).Should().Throw<ArgumentNullException>().WithParameterName("services");
        ((Action)(() => new ServiceCollection().AddInMemoryTenantStore<TenantInfo>((IEnumerable<TenantInfo>)null!))).Should().Throw<ArgumentNullException>().WithParameterName("tenants");
        ((Action)(() => ((IServiceCollection)null!).AddHttpRemoteTenantStore<TenantInfo>(dummyJsonTypeInfo))).Should().Throw<ArgumentNullException>().WithParameterName("services");
        ((Action)(() => new ServiceCollection().AddHttpRemoteTenantStore<TenantInfo>(jsonTypeInfo: null!))).Should().Throw<ArgumentNullException>().WithParameterName("jsonTypeInfo");

        // Keyed Singleton IMultiPlaneContextAccessor BEFORE Scoped IMultiPlaneContextAccessor MUST NOT trick AddMultiTenantJobExecutor into captive dependency!
        var scopedMpServices = new ServiceCollection();
        scopedMpServices.AddKeyedSingleton<IMultiPlaneContextAccessor>("keyed-singleton", new AmbientMultiPlaneContextAccessor());
        scopedMpServices.AddMultiPlaneExecutionContext(_ => MultiPlaneExecutionContext.Empty);
        scopedMpServices.AddMultiTenantJobExecutor<StubDiscoveryService>();
        StubDiscoveryService.NextScopes = [new(tid1, cid1)];
        await using (var spScopedMp = scopedMpServices.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }))
        {
            var execNoStore = spScopedMp.GetRequiredService<IMultiTenantJobExecutor>();
            bool storelessActive = false;
            var cNoStore = await execNoStore.ForEachActiveCompanyAsync("no-store-job", (_, scopedSp, _) =>
            {
                storelessActive = scopedSp.GetRequiredService<ITenantContext>().RequiredTenant.IsActive;
                return Task.CompletedTask;
            });
            cNoStore.Should().Be(1);
            storelessActive.Should().BeTrue();
        }

        // Bare scope factory WITHOUT IMultiPlaneContextAccessor registered in DI falls back to _contextAccessor
        var bareScopeServices = new ServiceCollection();
        await using (var bareSp = bareScopeServices.BuildServiceProvider())
        {
            var fallbackMp = new AmbientMultiPlaneContextAccessor();
            var bareExec = new MultiTenantJobExecutor(bareSp.GetRequiredService<IServiceScopeFactory>(), fallbackMp);
            IMultiPlaneContext? observedCtrlMp = null;
            await bareExec.ExecuteInControlPlaneAsync("bare-ctrl", (_, _) =>
            {
                observedCtrlMp = fallbackMp.Current;
                return Task.CompletedTask;
            });
            observedCtrlMp.Should().NotBeNull();
            observedCtrlMp!.Plane.Should().Be(ExecutionPlane.Control);
        }

        // Keyed IMultiPlaneContextAccessor before Singleton IMultiPlaneContextAccessor + AddMultiTenantJobExecutor
        var services = new ServiceCollection();
        services.AddSingleton("first-descriptor");
        var customSingletonMp = new AmbientMultiPlaneContextAccessor();
        services.AddKeyedScoped<IMultiPlaneContextAccessor>("keyed", (_, _) => new AmbientMultiPlaneContextAccessor());
        services.AddSingleton<IMultiPlaneContextAccessor>(customSingletonMp);
        services.AddMultiTenancy<TenantInfo>();
        services.AddInMemoryTenantStore<TenantInfo>(
        [
            new TenantInfo(tid1, "active-t1", isActive: true),
            new TenantInfo(tid2, "inactive-t2", isActive: false)
        ]);

        StubDiscoveryService.NextScopes =
        [
            new(tid1, cid1),
            new(tid2, cid2),
            new(TenantId.NewId(), Guid.NewGuid())
        ];

        var failures = new List<(string Job, TenantCompanyScope Scope, Exception Ex)>();
        services.AddMultiTenantJobExecutor<StubDiscoveryService>();

        await using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        _ = sp.GetRequiredService<IMultiTenantJobExecutor>();
        var executor = new MultiTenantJobExecutor(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IMultiPlaneContextAccessor>(),
            (job, sc, ex) => failures.Add((job, sc, ex)));

        (await ((Func<Task>)(() => executor.ForEachActiveCompanyAsync("  ", (_, _, _) => Task.CompletedTask)))
            .Should().ThrowAsync<ArgumentException>()).WithMessage("*Job name cannot be null or whitespace*");
        await ((Func<Task>)(() => executor.ForEachActiveCompanyAsync("valid-job", null!)))
            .Should().ThrowAsync<ArgumentNullException>();
        (await ((Func<Task>)(() => executor.ExecuteInControlPlaneAsync("  ", (_, _) => Task.CompletedTask)))
            .Should().ThrowAsync<ArgumentException>()).WithMessage("*Job name cannot be null or whitespace*");
        await ((Func<Task>)(() => executor.ExecuteInControlPlaneAsync("ctrl", null!))).Should().ThrowAsync<ArgumentNullException>();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await ((Func<Task>)(() => executor.ForEachActiveCompanyAsync("job", (_, _, _) => Task.CompletedTask, cts.Token)))
            .Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => executor.ExecuteInControlPlaneAsync("ctrl", (_, _) => Task.CompletedTask, cts.Token)))
            .Should().ThrowAsync<OperationCanceledException>();

        // Mid-loop cancellation before iteration 2
        using var midCts = new CancellationTokenSource();
        StubDiscoveryService.NextScopes = [new(tid1, cid1), new(tid1, cid2)];
        await ((Func<Task>)(() => executor.ForEachActiveCompanyAsync("mid-cancel", (_, _, _) =>
        {
            midCts.Cancel();
            return Task.CompletedTask;
        }, midCts.Token))).Should().ThrowAsync<OperationCanceledException>();

        StubDiscoveryService.NextScopes =
        [
            new(tid1, cid1),
            new(tid2, cid2),
            new(TenantId.NewId(), Guid.NewGuid())
        ];

        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData
        };
        ActivitySource.AddActivityListener(listener);
        var outerActivity = new Activity("outer").Start();
        Activity? leakedInner = null;
        Activity? leakedCtrl = null;
        try
        {
            var observedCorrelations = new List<string?>();
            var observedAuthenticated = new List<bool>();
            var observedBg = new List<bool>();
            var count = await executor.ForEachActiveCompanyAsync("nightly-close", (scope, scopedSp, ct) =>
            {
                // Intentionally DO NOT dispose/stop inner Activity so finally { Activity.Current = priorActivity; } is strictly tested!
                leakedInner = new Activity("leaked-inner").Start();
                var mp = scopedSp.GetRequiredService<IMultiPlaneContextAccessor>().Current;
                observedCorrelations.Add(mp.CorrelationId);
                observedAuthenticated.Add(mp.IsAuthenticated);
                observedBg.Add(mp.IsBackgroundExecution);
                return Task.CompletedTask;
            }, CancellationToken.None);

            count.Should().Be(1);
            Activity.Current.Should().BeSameAs(outerActivity);
            observedCorrelations.Should().ContainSingle().Which.Should().Be($"nightly-close:{cid1:N}");
            observedAuthenticated.Should().Equal(true);
            observedBg.Should().Equal(true);
            failures.Should().HaveCount(2);
            failures[0].Ex.Should().BeOfType<TenantInactiveException>();
            failures[1].Ex.Should().BeOfType<TenantNotFoundException>().Which.Message.Should().Contain("nightly-close");

            string? ctrlCorr = null;
            bool ctrlAuth = false;
            await executor.ExecuteInControlPlaneAsync("platform-sweep", (scopedSp, ct) =>
            {
                leakedCtrl = new Activity("leaked-ctrl").Start();
                var mp = scopedSp.GetRequiredService<IMultiPlaneContextAccessor>().Current;
                ctrlCorr = mp.CorrelationId;
                ctrlAuth = mp.IsAuthenticated;
                AmbientTenantContextHolder.Current.Should().BeNull();
                return Task.CompletedTask;
            }, CancellationToken.None);
            Activity.Current.Should().BeSameAs(outerActivity);
            ctrlCorr.Should().Be("platform-sweep:control");
            ctrlAuth.Should().BeTrue();
        }
        finally
        {
            leakedInner?.Dispose();
            leakedCtrl?.Dispose();
            outerActivity.Stop();
        }

        // DefaultTenantScopeFactory sets IsAuthenticated = true and IsBackgroundExecution = true on scoped IMultiPlaneContextAccessor
        var scopeFactory = sp.GetRequiredService<ITenantScopeFactory>();
        await using (var tScope = scopeFactory.CreateScope(new TenantInfo(tid1, "active-t1")))
        {
            var scopedPlane = tScope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>().Current;
            scopedPlane.IsAuthenticated.Should().BeTrue();
            scopedPlane.IsBackgroundExecution.Should().BeTrue();
            customSingletonMp.Current.IsAuthenticated.Should().BeTrue();
            customSingletonMp.Current.IsBackgroundExecution.Should().BeTrue();
        }
    }

    [Fact]
    public async Task CoreRemainingMutantKillers_VerifyExactDelegatesFallbacksAndUriBranches()
    {
        var tid1 = TenantId.NewId();
        var tid2 = TenantId.NewId();
        var cid1 = Guid.NewGuid();
        var cid2 = Guid.NewGuid();

        // 1. MultiTenancyHealthCheckExtensions: DI-registered instance wins over fallback new MultiTenancyHealthCheck(...)
        var customHc = new MultiTenancyHealthCheck();
        var hcServices = new ServiceCollection();
        hcServices.AddSingleton(customHc);
        using (var hcSp = hcServices.BuildServiceProvider())
        {
            var reg = MultiTenancyHealthCheckExtensions.CreateHealthCheckRegistration();
            reg.Factory(hcSp).Should().BeSameAs(customHc);
        }

        // 2. InMemoryTenantStore.TryAdd updates ByName index so subsequent lookup by slug succeeds
        var memStore = new InMemoryTenantStore<TenantInfo>();
        memStore.TryAdd(new TenantInfo(tid1, "try-added-slug")).Should().BeTrue();
        (await memStore.GetTenantByIdentifierAsync("try-added-slug")).Value.Id.Should().Be(tid1);

        // 3. CachedTenantStore.InvalidateByIdentifier early-return guard must NOT touch IMemoryCache.Remove on whitespace or >256 chars
        var spyCache = Substitute.For<IMemoryCache>();
        var innerSub = Substitute.For<ITenantStore<TenantInfo>, ITenantLookupStore<TenantInfo>>();
        var spyCached = new CachedTenantStore<TenantInfo>(innerSub, spyCache, Options.Create(new CachedTenantStoreOptions()));
        spyCached.InvalidateByIdentifier("   ");
        spyCached.InvalidateByIdentifier(new string('z', 257));
        spyCache.DidNotReceive().Remove(Arg.Any<object>());

        // 4. CachedTenantStoreExtensions removes stale InnerTenantStoreMarker and CachedTenantStore descriptors on re-decoration
        var redecServices = new ServiceCollection();
        redecServices.AddMemoryCache();
        redecServices.AddInMemoryTenantStore<TenantInfo>([new TenantInfo(tid1, "one")]);
        redecServices.AddCachedTenantStore<TenantInfo>();
        redecServices.AddScoped<CachedTenantStore<TenantInfo>>();
        redecServices.AddSingleton<ITenantStore<TenantInfo>>(new InMemoryTenantStore<TenantInfo>([new TenantInfo(tid2, "two")]));
        redecServices.AddCachedTenantStore<TenantInfo>();
        redecServices.Count(d => !d.IsKeyedService && d.ServiceType.Name.StartsWith("InnerTenantStoreMarker", StringComparison.Ordinal)).Should().Be(1);
        redecServices.Single(d => !d.IsKeyedService && d.ServiceType == typeof(CachedTenantStore<TenantInfo>)).Lifetime.Should().Be(ServiceLifetime.Singleton);

        // 5. ServiceCollectionExtensions.AddMultiTenantJobExecutor: root Singleton vs Scoped IMultiPlaneContextAccessor resolution
        var singletonMpResolved = 0;
        var rootMpInstance = new AmbientMultiPlaneContextAccessor();
        var diSingletonMp = new ServiceCollection();
        diSingletonMp.AddScoped(_ => "preceding-non-keyed-scoped");
        diSingletonMp.AddKeyedScoped<IMultiPlaneContextAccessor>("k", (_, _) => new AmbientMultiPlaneContextAccessor());
        diSingletonMp.AddSingleton<IMultiPlaneContextAccessor>(_ =>
        {
            singletonMpResolved++;
            return rootMpInstance;
        });
        diSingletonMp.AddMultiTenantJobExecutor<StubDiscoveryService>();
        await using (var spSing = diSingletonMp.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }))
        {
            _ = spSing.GetRequiredService<IMultiTenantJobExecutor>();
            singletonMpResolved.Should().Be(1);
        }

        var diScopedMp = new ServiceCollection();
        diScopedMp.AddSingleton("preceding-non-keyed-singleton");
        diScopedMp.AddScoped<IMultiPlaneContextAccessor>(_ => new AmbientMultiPlaneContextAccessor());
        diScopedMp.AddMultiTenantJobExecutor<StubDiscoveryService>();
        await using (var spScop = diScopedMp.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }))
        {
            _ = spScop.GetRequiredService<IMultiTenantJobExecutor>();
        }

        // 6. MultiTenantJobExecutor: prefers scoped IMultiPlaneContextAccessor over _contextAccessor, isolates Activity.Current across iterations, and rethrows mid-action cancellation
        var scopedSpyMp = Substitute.For<IMultiPlaneContextAccessor>();
        scopedSpyMp.BeginScope(Arg.Any<IMultiPlaneContext>()).Returns(Substitute.For<IDisposable>());
        var fallbackSpyMp = Substitute.For<IMultiPlaneContextAccessor>();
        var spyMpServices = new ServiceCollection();
        spyMpServices.AddMultiTenancy<TenantInfo>();
        spyMpServices.AddScoped(_ => scopedSpyMp);
        spyMpServices.AddScoped<ITenantCompanyDiscoveryService, StubDiscoveryService>();
        StubDiscoveryService.NextScopes = [new(tid1, cid1), new(tid2, cid2)];

        await using (var spySp = spyMpServices.BuildServiceProvider())
        {
            var spyExec = new MultiTenantJobExecutor(spySp.GetRequiredService<IServiceScopeFactory>(), fallbackSpyMp);
            using var rootAct = new Activity("job-root").Start();
            Activity? iter0Leaked = null;
            var iter1ObservedActName = string.Empty;
            try
            {
                await spyExec.ForEachActiveCompanyAsync("spy-job", (sc, _, _) =>
                {
                    if (sc.TenantId == tid1)
                    {
                        iter0Leaked = new Activity("iter0-unstopped").Start();
                    }
                    else
                    {
                        iter1ObservedActName = Activity.Current?.OperationName ?? string.Empty;
                    }

                    return Task.CompletedTask;
                });
            }
            finally
            {
                iter0Leaked?.Dispose();
                rootAct.Stop();
            }

            iter1ObservedActName.Should().Be("job-root", "finally block must restore Activity.Current between loop iterations");
            scopedSpyMp.Received(3).BeginScope(Arg.Any<IMultiPlaneContext>());
            fallbackSpyMp.DidNotReceive().BeginScope(Arg.Any<IMultiPlaneContext>());

            await spyExec.ExecuteInControlPlaneAsync("spy-ctrl", (_, _) => Task.CompletedTask);
            scopedSpyMp.Received(4).BeginScope(Arg.Any<IMultiPlaneContext>());
            fallbackSpyMp.DidNotReceive().BeginScope(Arg.Any<IMultiPlaneContext>());

            // Mid-action OperationCanceledException when token is canceled hits catch filter line 126
            using var actionCancelCts = new CancellationTokenSource();
            await ((Func<Task>)(() => spyExec.ForEachActiveCompanyAsync("cancel-inside", (_, _, ct) =>
            {
                actionCancelCts.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }, actionCancelCts.Token))).Should().ThrowAsync<OperationCanceledException>();
        }

        // 7. HttpRemoteTenantStore: custom JsonTypeInfo callback, late options.BaseAddress (null client.BaseAddress), HTTPS absolute template, and null-base relative fallback
        var customTypeInfoInvoked = false;
        var customTypeInfo = (JsonTypeInfo<TenantInfo>)new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver
            {
                Modifiers =
                {
                    ti =>
                    {
                        if (ti.Type == typeof(TenantInfo))
                        {
                            ti.OnDeserialized = _ => customTypeInfoInvoked = true;
                        }
                    }
                }
            }
        }.GetTypeInfo(typeof(TenantInfo));

        var okHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"id\":\"{tid1}\",\"name\":\"acme\",\"isActive\":true}}", Encoding.UTF8, "application/json")
        });

        var lateOpts = new HttpRemoteTenantStoreOptions { EndpointTemplate = "v2/tenants/{0}" };
        var lateClient = new HttpClient(okHandler);
        var lateStore = new HttpRemoteTenantStore<TenantInfo>(lateClient, Options.Create(lateOpts), customTypeInfo);
        lateClient.BaseAddress.Should().BeNull();

        // Null baseAddress + relative endpoint hits fallback line 293-295 and fails gracefully in HttpClient.GetAsync
        (await lateStore.GetTenantAsync(tid1)).Error.Code.Should().Be("RemoteStore.Unavailable");

        // Setting lateOpts.BaseAddress while lateClient.BaseAddress remains null forces line 286 true branch (new Uri(baseAddress, endpoint))
        lateOpts.BaseAddress = new Uri("https://late-options.example.com/root/");
        var lateRes = await lateStore.GetTenantAsync(tid1);
        lateRes.IsSuccess.Should().BeTrue();
        customTypeInfoInvoked.Should().BeTrue();
        okHandler.LastRequestUri!.AbsoluteUri.Should().Be($"https://late-options.example.com/root/v2/tenants/{tid1.Value}");

        // Client BaseAddress subpath vs options BaseAddress subpath proves _httpClient.BaseAddress ?? _options.BaseAddress left precedence
        var subClient = new HttpClient(okHandler) { BaseAddress = new Uri("https://client-sub.example.com/cpath/") };
        var subStore = new HttpRemoteTenantStore<TenantInfo>(
            subClient,
            Options.Create(new HttpRemoteTenantStoreOptions
            {
                BaseAddress = new Uri("https://opts-sub.example.com/opath/"),
                EndpointTemplate = "tenants/{0}"
            }));
        (await subStore.GetTenantAsync(tid1)).IsSuccess.Should().BeTrue();
        okHandler.LastRequestUri!.AbsoluteUri.Should().Be($"https://client-sub.example.com/cpath/tenants/{tid1.Value}");

        // HTTPS absolute endpoint template succeeds on line 263-274
        var absHttpsStore = new HttpRemoteTenantStore<TenantInfo>(
            new HttpClient(okHandler),
            Options.Create(new HttpRemoteTenantStoreOptions
            {
                EndpointTemplate = "https://abs-https.example.com/api/tenants/{0}",
                RequireHttps = true
            }));
        (await absHttpsStore.GetTenantAsync(tid1)).IsSuccess.Should().BeTrue();
        okHandler.LastRequestUri!.Host.Should().Be("abs-https.example.com");
    }
}
