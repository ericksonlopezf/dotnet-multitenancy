// Copyright © Erickson Lopez. MIT License.
using System;
using System.Linq;
using System.Text;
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

public class TenantDistributedCacheDecoratorTests
{
    private static readonly Guid TenantGuid = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly TenantId TestTenantId = new(TenantGuid);
    private readonly IDistributedCache _innerCache;
    private readonly ITenantContextAccessor _accessor;
    private readonly ITenantContext _tenantContext;
    private readonly ITenantInfo _tenantInfo;

    public TenantDistributedCacheDecoratorTests()
    {
        _innerCache = Substitute.For<IDistributedCache>();
        _accessor = Substitute.For<ITenantContextAccessor>();
        _tenantContext = Substitute.For<ITenantContext>();
        _tenantInfo = Substitute.For<ITenantInfo>();

        _tenantInfo.Id.Returns(TestTenantId);
        _tenantInfo.IsActive.Returns(true);

        _tenantContext.Tenant.Returns(_tenantInfo);
        _tenantContext.IsResolved.Returns(true);
        _tenantContext.RequiredTenant.Returns(_tenantInfo);

        _accessor.TenantContext.Returns(_tenantContext);
    }

    [Fact]
    public void Constructor_NullInnerCache_ThrowsArgumentNullException()
    {
        var act = () => new TenantDistributedCacheDecorator(null!, _accessor);
        act.Should().Throw<ArgumentNullException>().WithParameterName("innerCache");
    }

    [Fact]
    public void Constructor_NullAccessor_ThrowsArgumentNullException()
    {
        var act = () => new TenantDistributedCacheDecorator(_innerCache, null!);
        act.Should().Throw<ArgumentNullException>().WithParameterName("tenantContextAccessor");
    }

    [Fact]
    public void Get_PrefixedKey_ForwardsToInnerCache()
    {
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);
        var expectedBytes = Encoding.UTF8.GetBytes("test-value");
        var expectedKey = $"t:{TenantGuid:N}:my-key";

        _innerCache.Get(expectedKey).Returns(expectedBytes);

        var result = decorator.Get("my-key");

        result.Should().BeEquivalentTo(expectedBytes);
        _innerCache.Received(1).Get(expectedKey);
    }

    [Fact]
    public async Task GetAsync_PrefixedKey_ForwardsToInnerCacheWithCancellationToken()
    {
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);
        var expectedBytes = Encoding.UTF8.GetBytes("test-value");
        var expectedKey = $"t:{TenantGuid:N}:my-key";
        using var cts = new CancellationTokenSource();

        _innerCache.GetAsync(expectedKey, cts.Token).Returns(expectedBytes);

        var result = await decorator.GetAsync("my-key", cts.Token);

        result.Should().BeEquivalentTo(expectedBytes);
        await _innerCache.Received(1).GetAsync(expectedKey, cts.Token);
    }

    [Fact]
    public void Set_PrefixedKey_ForwardsToInnerCache()
    {
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);
        var bytes = Encoding.UTF8.GetBytes("payload");
        var options = new DistributedCacheEntryOptions();
        var expectedKey = $"t:{TenantGuid:N}:my-key";

        decorator.Set("my-key", bytes, options);

        _innerCache.Received(1).Set(expectedKey, bytes, options);
    }

    [Fact]
    public async Task SetAsync_PrefixedKey_ForwardsToInnerCacheWithCancellationToken()
    {
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);
        var bytes = Encoding.UTF8.GetBytes("payload");
        var options = new DistributedCacheEntryOptions();
        var expectedKey = $"t:{TenantGuid:N}:my-key";
        using var cts = new CancellationTokenSource();

        await decorator.SetAsync("my-key", bytes, options, cts.Token);

        await _innerCache.Received(1).SetAsync(expectedKey, bytes, options, cts.Token);
    }

    [Fact]
    public void Refresh_PrefixedKey_ForwardsToInnerCache()
    {
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);
        var expectedKey = $"t:{TenantGuid:N}:my-key";

        decorator.Refresh("my-key");

        _innerCache.Received(1).Refresh(expectedKey);
    }

    [Fact]
    public async Task RefreshAsync_PrefixedKey_ForwardsToInnerCacheWithCancellationToken()
    {
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);
        var expectedKey = $"t:{TenantGuid:N}:my-key";
        using var cts = new CancellationTokenSource();

        await decorator.RefreshAsync("my-key", cts.Token);

        await _innerCache.Received(1).RefreshAsync(expectedKey, cts.Token);
    }

    [Fact]
    public void Remove_PrefixedKey_ForwardsToInnerCache()
    {
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);
        var expectedKey = $"t:{TenantGuid:N}:my-key";

        decorator.Remove("my-key");

        _innerCache.Received(1).Remove(expectedKey);
    }

    [Fact]
    public async Task RemoveAsync_PrefixedKey_ForwardsToInnerCacheWithCancellationToken()
    {
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);
        var expectedKey = $"t:{TenantGuid:N}:my-key";
        using var cts = new CancellationTokenSource();

        await decorator.RemoveAsync("my-key", cts.Token);

        await _innerCache.Received(1).RemoveAsync(expectedKey, cts.Token);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void KeyValidation_ThrowsArgumentException(string? invalidKey)
    {
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);

        var actGet = () => decorator.Get(invalidKey!);
        actGet.Should().Throw<ArgumentException>();

        var actSet = () => decorator.Set(invalidKey!, [1, 2], new DistributedCacheEntryOptions());
        actSet.Should().Throw<ArgumentException>();

        var actRefresh = () => decorator.Refresh(invalidKey!);
        actRefresh.Should().Throw<ArgumentException>();

        var actRemove = () => decorator.Remove(invalidKey!);
        actRemove.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void FailClosed_NullTenantContext_ThrowsTenantNotFoundException()
    {
        _accessor.TenantContext.Returns((ITenantContext?)null);
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);

        var act = () => decorator.Get("key");
        act.Should().Throw<TenantNotFoundException>()
            .WithMessage("Cannot perform multi-tenant cache operations outside an active tenant context.");
    }

    [Fact]
    public async Task FailClosed_NullTenantContextAsync_ThrowsTenantNotFoundException()
    {
        _accessor.TenantContext.Returns((ITenantContext?)null);
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);

        var act = () => decorator.GetAsync("key");
        await act.Should().ThrowAsync<TenantNotFoundException>();
    }

    [Fact]
    public void FailClosed_UnresolvedTenant_ThrowsTenantNotFoundException()
    {
        _tenantContext.RequiredTenant.Returns(_ => throw new TenantNotFoundException("Unresolved tenant."));
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);

        var act = () => decorator.Get("key");
        act.Should().Throw<TenantNotFoundException>();
    }

    [Fact]
    public void FailClosed_InactiveTenant_ThrowsTenantInactiveException()
    {
        _tenantContext.RequiredTenant.Returns(_ => throw new TenantInactiveException(TestTenantId, "Tenant inactive."));
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);

        var act = () => decorator.Get("key");
        act.Should().Throw<TenantInactiveException>();
    }

    [Fact]
    public async Task SetAndSetAsync_NullValueOrNullOptions_ThrowArgumentNullExceptionWithoutContactingCache()
    {
        var decorator = new TenantDistributedCacheDecorator(_innerCache, _accessor);
        var options = new DistributedCacheEntryOptions();
        var payload = new byte[] { 1 };

        Action nullVal = () => decorator.Set("key", null!, options);
        nullVal.Should().Throw<ArgumentNullException>().WithParameterName("value");

        Action nullOpt = () => decorator.Set("key", payload, null!);
        nullOpt.Should().Throw<ArgumentNullException>().WithParameterName("options");

        Func<Task> nullValAsync = () => decorator.SetAsync("key", null!, options);
        await nullValAsync.Should().ThrowAsync<ArgumentNullException>();

        Func<Task> nullOptAsync = () => decorator.SetAsync("key", payload, null!);
        await nullOptAsync.Should().ThrowAsync<ArgumentNullException>();

        _innerCache.DidNotReceive().Set(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>());
        await _innerCache.DidNotReceive().SetAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<DistributedCacheEntryOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AddTenantDistributedCache_WithKeyedDescriptorsAndDirectDecoratorDescriptor_DecoratesNonKeyedIdempotently()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _accessor);
        services.AddKeyedSingleton<IDistributedCache>("keyed", _innerCache);
        services.AddSingleton<IDistributedCache>(_innerCache);

        services.AddTenantDistributedCache();
        services.AddTenantDistributedCache();

        using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var resolved = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        resolved.Should().BeOfType<TenantDistributedCacheDecorator>();

        // Also verify ImplementationType == typeof(TenantDistributedCacheDecorator) early-return branch
        var preDecoratedServices = new ServiceCollection();
        preDecoratedServices.AddScoped<IDistributedCache, TenantDistributedCacheDecorator>();
        preDecoratedServices.AddTenantDistributedCache().Should().BeSameAs(preDecoratedServices);

        // Re-decorating after registering a replacement cache provider removes prior InnerDistributedCacheMarker descriptor
        var secondCache = Substitute.For<IDistributedCache>();
        services.AddSingleton<IDistributedCache>(secondCache);
        services.AddTenantDistributedCache();
        services.Count(d => !d.IsKeyedService && d.ServiceType.Name == "InnerDistributedCacheMarker").Should().Be(1);
    }
}
