// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Caching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.Caching.Tests;

public sealed class TenantDistributedCacheAdversarialTests
{
    private static readonly Guid GuidTenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid GuidTenantB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private readonly TenantId _tenantIdA = new(GuidTenantA);
    private readonly TenantId _tenantIdB = new(GuidTenantB);

    private readonly ITenantInfo _infoA;
    private readonly ITenantInfo _infoB;
    private readonly ITenantContext _contextA;
    private readonly ITenantContext _contextB;

    public TenantDistributedCacheAdversarialTests()
    {
        _infoA = Substitute.For<ITenantInfo>();
        _infoA.Id.Returns(_tenantIdA);
        _infoA.IsActive.Returns(true);

        _infoB = Substitute.For<ITenantInfo>();
        _infoB.Id.Returns(_tenantIdB);
        _infoB.IsActive.Returns(true);

        _contextA = Substitute.For<ITenantContext>();
        _contextA.Tenant.Returns(_infoA);
        _contextA.IsResolved.Returns(true);
        _contextA.RequiredTenant.Returns(_infoA);

        _contextB = Substitute.For<ITenantContext>();
        _contextB.Tenant.Returns(_infoB);
        _contextB.IsResolved.Returns(true);
        _contextB.RequiredTenant.Returns(_infoB);
    }

    [Fact]
    public async Task CrossTenantKeyPollution_TenantACannotOverwriteOrReadTenantB()
    {
        var memoryCache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var accessor = Substitute.For<ITenantContextAccessor>();
        var decorator = new TenantDistributedCacheDecorator(memoryCache, accessor);

        var sharedKey = "shared-configuration-key";
        var valueA = Encoding.UTF8.GetBytes("ValueA-SecretTenantA");
        var valueB = Encoding.UTF8.GetBytes("ValueB-SecretTenantB");
        var options = new DistributedCacheEntryOptions();

        // 1. Tenant A writes "ValueA"
        accessor.TenantContext.Returns(_contextA);
        await decorator.SetAsync(sharedKey, valueA, options);

        // 2. Tenant B writes "ValueB" under identical logical key
        accessor.TenantContext.Returns(_contextB);
        await decorator.SetAsync(sharedKey, valueB, options);

        // 3. Verify Tenant A reads strictly "ValueA" and not "ValueB"
        accessor.TenantContext.Returns(_contextA);
        var readA = await decorator.GetAsync(sharedKey);
        readA.Should().NotBeNull();
        Encoding.UTF8.GetString(readA!).Should().Be("ValueA-SecretTenantA");

        // 4. Verify Tenant B reads strictly "ValueB" and not "ValueA"
        accessor.TenantContext.Returns(_contextB);
        var readB = await decorator.GetAsync(sharedKey);
        readB.Should().NotBeNull();
        Encoding.UTF8.GetString(readB!).Should().Be("ValueB-SecretTenantB");

        // 5. Tenant A removes the key; Tenant B is unaffected
        accessor.TenantContext.Returns(_contextA);
        await decorator.RemoveAsync(sharedKey);

        (await decorator.GetAsync(sharedKey)).Should().BeNull();

        accessor.TenantContext.Returns(_contextB);
        var postDeleteB = await decorator.GetAsync(sharedKey);
        postDeleteB.Should().NotBeNull();
        Encoding.UTF8.GetString(postDeleteB!).Should().Be("ValueB-SecretTenantB");

        // 6. Tenant A refreshes key; Tenant B remains intact
        accessor.TenantContext.Returns(_contextA);
        decorator.Refresh(sharedKey); // No-op for missing key

        accessor.TenantContext.Returns(_contextB);
        decorator.Refresh(sharedKey);
        var postRefreshB = decorator.Get(sharedKey);
        postRefreshB.Should().NotBeNull();
        Encoding.UTF8.GetString(postRefreshB!).Should().Be("ValueB-SecretTenantB");
    }

    [Fact]
    public async Task CrossTenantKeyPollution_KeyPrefixMimicryAttack_CannotCollide()
    {
        var memoryCache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var accessor = Substitute.For<ITenantContextAccessor>();
        var decorator = new TenantDistributedCacheDecorator(memoryCache, accessor);

        // Adversary Tenant A crafts a key that mimics Tenant B's prefixed key pattern
        var targetLogicalKey = "secret-token";
        var spoofedKey = $"t:{_tenantIdB.Value:N}:{targetLogicalKey}";

        var legitData = Encoding.UTF8.GetBytes("LegitimateTenantBData");
        var spoofedData = Encoding.UTF8.GetBytes("SpoofedDataFromTenantA");
        var options = new DistributedCacheEntryOptions();

        // Tenant B sets its legitimate key
        accessor.TenantContext.Returns(_contextB);
        await decorator.SetAsync(targetLogicalKey, legitData, options);

        // Tenant A tries to overwrite Tenant B by supplying the spoofed key
        accessor.TenantContext.Returns(_contextA);
        await decorator.SetAsync(spoofedKey, spoofedData, options);

        // Assert: Tenant B's legitimate key is NOT overwritten
        accessor.TenantContext.Returns(_contextB);
        var actualB = await decorator.GetAsync(targetLogicalKey);
        actualB.Should().NotBeNull();
        Encoding.UTF8.GetString(actualB!).Should().Be("LegitimateTenantBData");

        // Assert: Tenant A's key was partitioned under Tenant A's own prefix
        accessor.TenantContext.Returns(_contextA);
        var actualA = await decorator.GetAsync(spoofedKey);
        actualA.Should().NotBeNull();
        Encoding.UTF8.GetString(actualA!).Should().Be("SpoofedDataFromTenantA");

        // Underlying physical keys verify complete isolation
        var physicalKeyA = await memoryCache.GetAsync($"t:{_tenantIdA.Value:N}:{spoofedKey}");
        var physicalKeyB = await memoryCache.GetAsync($"t:{_tenantIdB.Value:N}:{targetLogicalKey}");
        physicalKeyA.Should().BeEquivalentTo(spoofedData);
        physicalKeyB.Should().BeEquivalentTo(legitData);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("\r\n")]
    [InlineData("\n")]
    public async Task EdgeCases_EmptyOrWhitespaceKeys_ThrowArgumentExceptionWithoutContactingCache(string? invalidKey)
    {
        var innerCache = Substitute.For<IDistributedCache>();
        var accessor = Substitute.For<ITenantContextAccessor>();
        accessor.TenantContext.Returns(_contextA);

        var decorator = new TenantDistributedCacheDecorator(innerCache, accessor);
        var dummyBytes = new byte[] { 1, 2, 3 };
        var options = new DistributedCacheEntryOptions();

        // Synchronous operations
        Action actGet = () => decorator.Get(invalidKey!);
        actGet.Should().Throw<ArgumentException>();

        Action actSet = () => decorator.Set(invalidKey!, dummyBytes, options);
        actSet.Should().Throw<ArgumentException>();

        // Key validation must precede value/options null validation (kills L56 statement removal mutant)
        Action actSetNullValue = () => decorator.Set(invalidKey!, null!, null!);
        actSetNullValue.Should().Throw<ArgumentException>().WithParameterName("key");

        Action actRefresh = () => decorator.Refresh(invalidKey!);
        actRefresh.Should().Throw<ArgumentException>();

        Action actRemove = () => decorator.Remove(invalidKey!);
        actRemove.Should().Throw<ArgumentException>();

        // Asynchronous operations
        Func<Task> actGetAsync = async () => await decorator.GetAsync(invalidKey!);
        await actGetAsync.Should().ThrowAsync<ArgumentException>();

        Func<Task> actSetAsync = async () => await decorator.SetAsync(invalidKey!, dummyBytes, options);
        await actSetAsync.Should().ThrowAsync<ArgumentException>();

        // Key validation must precede value/options null validation in SetAsync (kills L70 statement removal mutant)
        Func<Task> actSetAsyncNullValue = async () => await decorator.SetAsync(invalidKey!, null!, null!);
        (await actSetAsyncNullValue.Should().ThrowAsync<ArgumentException>()).WithParameterName("key");

        Func<Task> actRefreshAsync = async () => await decorator.RefreshAsync(invalidKey!);
        await actRefreshAsync.Should().ThrowAsync<ArgumentException>();

        Func<Task> actRemoveAsync = async () => await decorator.RemoveAsync(invalidKey!);
        await actRemoveAsync.Should().ThrowAsync<ArgumentException>();

        // Verify underlying cache was never touched
        innerCache.Received(0).Get(Arg.Any<string>());
        await innerCache.Received(0).GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Set(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>());
        await innerCache.Received(0).SetAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Refresh(Arg.Any<string>());
        await innerCache.Received(0).RefreshAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Remove(Arg.Any<string>());
        await innerCache.Received(0).RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EdgeCases_SpecialCharactersAndColonsInKey_PreservesDataIntegrity()
    {
        var memoryCache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var accessor = Substitute.For<ITenantContextAccessor>();
        accessor.TenantContext.Returns(_contextA);
        var decorator = new TenantDistributedCacheDecorator(memoryCache, accessor);

        var complexKeys = new[]
        {
            "user:profile:12345:settings:theme",
            "org::deep::nested::resource",
            "key-with-dashes_and_underscores.and.dots",
            "ñáéíóú-ユーザー-🔥-🚀-кириллица",
            "!@#$%^&*()_+=-[]{}|;':\",.<>?/",
            "key\twith\tsome\tcharacters\0inside"
        };

        var options = new DistributedCacheEntryOptions();

        foreach (var key in complexKeys)
        {
            var payload = Encoding.UTF8.GetBytes($"Payload for {key}");

            // Set & Get
            await decorator.SetAsync(key, payload, options);
            var retrieved = await decorator.GetAsync(key);
            retrieved.Should().NotBeNull();
            Encoding.UTF8.GetString(retrieved!).Should().Be($"Payload for {key}");

            // Refresh
            await decorator.RefreshAsync(key);

            // Remove
            await decorator.RemoveAsync(key);
            (await decorator.GetAsync(key)).Should().BeNull();
        }
    }

    [Fact]
    public async Task EdgeCases_ZeroLengthPayload_Succeeds()
    {
        var memoryCache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var accessor = Substitute.For<ITenantContextAccessor>();
        accessor.TenantContext.Returns(_contextA);
        var decorator = new TenantDistributedCacheDecorator(memoryCache, accessor);

        var key = "empty-payload-key";
        var emptyBytes = Array.Empty<byte>();
        var options = new DistributedCacheEntryOptions();

        await decorator.SetAsync(key, emptyBytes, options);
        var retrieved = await decorator.GetAsync(key);

        retrieved.Should().NotBeNull();
        retrieved.Should().BeEmpty();
    }

    [Fact]
    public async Task EdgeCases_LargePayload_5MB_PreservesIntegrity()
    {
        var memoryCache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var accessor = Substitute.For<ITenantContextAccessor>();
        accessor.TenantContext.Returns(_contextA);
        var decorator = new TenantDistributedCacheDecorator(memoryCache, accessor);

        var key = "large-payload-key";
        var largeBytes = new byte[5 * 1024 * 1024]; // 5 MB
        new Random(42).NextBytes(largeBytes);
        var options = new DistributedCacheEntryOptions();

        await decorator.SetAsync(key, largeBytes, options);
        var retrieved = await decorator.GetAsync(key);

        retrieved.Should().NotBeNull();
        retrieved!.Length.Should().Be(largeBytes.Length);
        retrieved.Should().BeEquivalentTo(largeBytes);
    }

    [Fact]
    public async Task FailClosed_UnresolvedTenant_ThrowsWithoutContactingInnerCache()
    {
        var innerCache = Substitute.For<IDistributedCache>();
        var accessor = Substitute.For<ITenantContextAccessor>();
        var unresolvedContext = Substitute.For<ITenantContext>();
        unresolvedContext.IsResolved.Returns(false);
        unresolvedContext.RequiredTenant.Returns(_ => throw new TenantNotFoundException("Tenant is unresolved."));
        accessor.TenantContext.Returns(unresolvedContext);

        var decorator = new TenantDistributedCacheDecorator(innerCache, accessor);
        var options = new DistributedCacheEntryOptions();
        var dummyBytes = new byte[] { 1 };

        // Synchronous methods
        Assert.Throws<TenantNotFoundException>(() => decorator.Get("key"));
        Assert.Throws<TenantNotFoundException>(() => decorator.Set("key", dummyBytes, options));
        Assert.Throws<TenantNotFoundException>(() => decorator.Refresh("key"));
        Assert.Throws<TenantNotFoundException>(() => decorator.Remove("key"));

        // Asynchronous methods
        await Assert.ThrowsAsync<TenantNotFoundException>(() => decorator.GetAsync("key"));
        await Assert.ThrowsAsync<TenantNotFoundException>(() => decorator.SetAsync("key", dummyBytes, options));
        await Assert.ThrowsAsync<TenantNotFoundException>(() => decorator.RefreshAsync("key"));
        await Assert.ThrowsAsync<TenantNotFoundException>(() => decorator.RemoveAsync("key"));

        // Inner cache must NEVER be contacted
        innerCache.Received(0).Get(Arg.Any<string>());
        await innerCache.Received(0).GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Set(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>());
        await innerCache.Received(0).SetAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Refresh(Arg.Any<string>());
        await innerCache.Received(0).RefreshAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Remove(Arg.Any<string>());
        await innerCache.Received(0).RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FailClosed_InactiveTenant_ThrowsWithoutContactingInnerCache()
    {
        var innerCache = Substitute.For<IDistributedCache>();
        var accessor = Substitute.For<ITenantContextAccessor>();
        var inactiveContext = Substitute.For<ITenantContext>();
        inactiveContext.IsResolved.Returns(true);
        inactiveContext.RequiredTenant.Returns(_ => throw new TenantInactiveException(_tenantIdA, "Tenant is deactivated."));
        accessor.TenantContext.Returns(inactiveContext);

        var decorator = new TenantDistributedCacheDecorator(innerCache, accessor);
        var options = new DistributedCacheEntryOptions();
        var dummyBytes = new byte[] { 1 };

        // Synchronous methods
        Assert.Throws<TenantInactiveException>(() => decorator.Get("key"));
        Assert.Throws<TenantInactiveException>(() => decorator.Set("key", dummyBytes, options));
        Assert.Throws<TenantInactiveException>(() => decorator.Refresh("key"));
        Assert.Throws<TenantInactiveException>(() => decorator.Remove("key"));

        // Asynchronous methods
        await Assert.ThrowsAsync<TenantInactiveException>(() => decorator.GetAsync("key"));
        await Assert.ThrowsAsync<TenantInactiveException>(() => decorator.SetAsync("key", dummyBytes, options));
        await Assert.ThrowsAsync<TenantInactiveException>(() => decorator.RefreshAsync("key"));
        await Assert.ThrowsAsync<TenantInactiveException>(() => decorator.RemoveAsync("key"));

        // Inner cache must NEVER be contacted
        innerCache.Received(0).Get(Arg.Any<string>());
        await innerCache.Received(0).GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Set(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>());
        await innerCache.Received(0).SetAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Refresh(Arg.Any<string>());
        await innerCache.Received(0).RefreshAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Remove(Arg.Any<string>());
        await innerCache.Received(0).RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FailClosed_NullTenantContext_ThrowsWithoutContactingInnerCache()
    {
        var innerCache = Substitute.For<IDistributedCache>();
        var accessor = Substitute.For<ITenantContextAccessor>();
        accessor.TenantContext.Returns((ITenantContext?)null);

        var decorator = new TenantDistributedCacheDecorator(innerCache, accessor);
        var options = new DistributedCacheEntryOptions();
        var dummyBytes = new byte[] { 1 };

        // Synchronous methods
        Assert.Throws<TenantNotFoundException>(() => decorator.Get("key"));
        Assert.Throws<TenantNotFoundException>(() => decorator.Set("key", dummyBytes, options));
        Assert.Throws<TenantNotFoundException>(() => decorator.Refresh("key"));
        Assert.Throws<TenantNotFoundException>(() => decorator.Remove("key"));

        // Asynchronous methods
        await Assert.ThrowsAsync<TenantNotFoundException>(() => decorator.GetAsync("key"));
        await Assert.ThrowsAsync<TenantNotFoundException>(() => decorator.SetAsync("key", dummyBytes, options));
        await Assert.ThrowsAsync<TenantNotFoundException>(() => decorator.RefreshAsync("key"));
        await Assert.ThrowsAsync<TenantNotFoundException>(() => decorator.RemoveAsync("key"));

        // Inner cache must NEVER be contacted
        innerCache.Received(0).Get(Arg.Any<string>());
        await innerCache.Received(0).GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Set(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>());
        await innerCache.Received(0).SetAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Refresh(Arg.Any<string>());
        await innerCache.Received(0).RefreshAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        innerCache.Received(0).Remove(Arg.Any<string>());
        await innerCache.Received(0).RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancellationTokenPropagation_CancelledToken_ThrowsOperationCanceledExceptionImmediately()
    {
        var innerCache = Substitute.For<IDistributedCache>();
        var accessor = Substitute.For<ITenantContextAccessor>();
        accessor.TenantContext.Returns(_contextA);

        using var cts = new CancellationTokenSource();
        cts.Cancel(); // Pre-cancelled token

        // Configure inner cache to exhibit standard distributed cache cancellation behavior
        innerCache.GetAsync(Arg.Any<string>(), cts.Token)
            .Returns(_ => Task.FromCanceled<byte[]?>(cts.Token));
        innerCache.SetAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>(), cts.Token)
            .Returns(_ => Task.FromCanceled(cts.Token));
        innerCache.RefreshAsync(Arg.Any<string>(), cts.Token)
            .Returns(_ => Task.FromCanceled(cts.Token));
        innerCache.RemoveAsync(Arg.Any<string>(), cts.Token)
            .Returns(_ => Task.FromCanceled(cts.Token));

        var decorator = new TenantDistributedCacheDecorator(innerCache, accessor);
        var dummyBytes = new byte[] { 1, 2, 3 };
        var options = new DistributedCacheEntryOptions();

        // GetAsync with cancelled token throws OperationCanceledException
        var actGet = () => decorator.GetAsync("testKey", cts.Token);
        await actGet.Should().ThrowAsync<OperationCanceledException>();

        // SetAsync with cancelled token throws OperationCanceledException
        var actSet = () => decorator.SetAsync("testKey", dummyBytes, options, cts.Token);
        await actSet.Should().ThrowAsync<OperationCanceledException>();

        // RefreshAsync with cancelled token throws OperationCanceledException
        var actRefresh = () => decorator.RefreshAsync("testKey", cts.Token);
        await actRefresh.Should().ThrowAsync<OperationCanceledException>();

        // RemoveAsync with cancelled token throws OperationCanceledException
        var actRemove = () => decorator.RemoveAsync("testKey", cts.Token);
        await actRemove.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task CancellationTokenPropagation_PropagatesExactTokenToInnerCache()
    {
        var innerCache = Substitute.For<IDistributedCache>();
        var accessor = Substitute.For<ITenantContextAccessor>();
        accessor.TenantContext.Returns(_contextA);
        var decorator = new TenantDistributedCacheDecorator(innerCache, accessor);

        using var cts = new CancellationTokenSource();
        var expectedKey = $"t:{_tenantIdA.Value:N}:my-key";
        var dummyBytes = new byte[] { 42 };
        var options = new DistributedCacheEntryOptions();

        await decorator.GetAsync("my-key", cts.Token);
        await innerCache.Received(1).GetAsync(expectedKey, cts.Token);

        await decorator.SetAsync("my-key", dummyBytes, options, cts.Token);
        await innerCache.Received(1).SetAsync(expectedKey, dummyBytes, options, cts.Token);

        await decorator.RefreshAsync("my-key", cts.Token);
        await innerCache.Received(1).RefreshAsync(expectedKey, cts.Token);

        await decorator.RemoveAsync("my-key", cts.Token);
        await innerCache.Received(1).RemoveAsync(expectedKey, cts.Token);
    }

    [Fact]
    public async Task DependencyInjection_ScopedContainer_PreservesSingletonUnderlyingCacheAcrossScopes()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();

        // Register accessor backed by AsyncLocal
        var accessor = new AsyncLocalTenantContextAccessor();
        services.AddSingleton<ITenantContextAccessor>(accessor);

        services.AddTenantDistributedCache();

        var rootProvider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        // Scope 1: Tenant A
        using var scope1 = rootProvider.CreateScope();
        var cache1 = scope1.ServiceProvider.GetRequiredService<IDistributedCache>();

        // Scope 2: Tenant B
        using var scope2 = rootProvider.CreateScope();
        var cache2 = scope2.ServiceProvider.GetRequiredService<IDistributedCache>();

        // Assert: Distinct scoped decorator instances
        cache1.Should().NotBeSameAs(cache2);
        cache1.Should().BeOfType<TenantDistributedCacheDecorator>();
        cache2.Should().BeOfType<TenantDistributedCacheDecorator>();

        // Assert: Underlying singleton MemoryDistributedCache is identical across scopes
        var underlying1 = scope1.ServiceProvider.GetRequiredService<MemoryDistributedCache>();
        var underlying2 = scope2.ServiceProvider.GetRequiredService<MemoryDistributedCache>();
        underlying1.Should().BeSameAs(underlying2);

        // End-to-end data test: Scope 1 writes as Tenant A
        accessor.TenantContext = _contextA;
        await cache1.SetStringAsync("scope-test-key", "DataFromScope1");

        // Scope 2 as Tenant B cannot see Tenant A's data
        accessor.TenantContext = _contextB;
        var scope2Read = await cache2.GetStringAsync("scope-test-key");
        scope2Read.Should().BeNull();

        // Scope 3 as Tenant A can read Tenant A's data from the shared underlying cache
        using var scope3 = rootProvider.CreateScope();
        var cache3 = scope3.ServiceProvider.GetRequiredService<IDistributedCache>();
        cache3.Should().NotBeSameAs(cache1);
        cache3.Should().NotBeSameAs(cache2);

        accessor.TenantContext = _contextA;
        var scope3Read = await cache3.GetStringAsync("scope-test-key");
        scope3Read.Should().Be("DataFromScope1");

        // Re-decorating after appending a newer IDistributedCache must purge stale InnerDistributedCacheMarker descriptors (kills L47 mutant)
        var redecorateServices = new ServiceCollection();
        var cacheOne = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var cacheTwo = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        redecorateServices.AddSingleton<ITenantContextAccessor>(accessor);
        redecorateServices.AddSingleton<IDistributedCache>(cacheOne);
        redecorateServices.AddTenantDistributedCache();
        redecorateServices.AddSingleton<IDistributedCache>(cacheTwo);
        redecorateServices.AddTenantDistributedCache();

        System.Linq.Enumerable.Count(redecorateServices, d => d.ServiceType == typeof(InnerDistributedCacheMarker)).Should().Be(1);
    }

    private sealed class AsyncLocalTenantContextAccessor : ITenantContextAccessor
    {
        private static readonly AsyncLocal<ITenantContext?> _current = new();

        public ITenantContext? TenantContext
        {
            get => _current.Value;
            set => _current.Value = value;
        }
    }
}
