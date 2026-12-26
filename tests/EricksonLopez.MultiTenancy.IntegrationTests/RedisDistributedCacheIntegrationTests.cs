// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Caching;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Testcontainers.Redis;
using Xunit;

namespace EricksonLopez.MultiTenancy.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class RedisDistributedCacheIntegrationTests : IAsyncLifetime
{
    private readonly RedisContainer _container = new RedisBuilder("redis:7-alpine").Build();
    private ConnectionMultiplexer _redis = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _redis = await ConnectionMultiplexer.ConnectAsync(_container.GetConnectionString());
    }

    public async Task DisposeAsync()
    {
        if (_redis is not null)
        {
            await _redis.CloseAsync();
            _redis.Dispose();
        }

        await _container.DisposeAsync();
    }

    [Fact]
    public async Task TenantDistributedCacheDecorator_LiveRedis_PartitionsKeysAndPreventsCrossTenantReads()
    {
        var tenantA = new TenantInfo(TenantId.NewId(), "Redis Tenant A", isActive: true);
        var tenantB = new TenantInfo(TenantId.NewId(), "Redis Tenant B", isActive: true);
        var services = new ServiceCollection();
        services.AddScoped<ITenantContextAccessor, ScopedTenantContextAccessor>();
        services.AddSingleton<IDistributedCache>(new RedisTestDistributedCache(_redis.GetDatabase()));
        services.AddTenantDistributedCache();

        await using var provider = services.BuildServiceProvider();

        using (var scopeA = provider.CreateScope())
        {
            scopeA.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext = new TestTenantContext(tenantA);
            var cacheA = scopeA.ServiceProvider.GetRequiredService<IDistributedCache>();
            await cacheA.SetAsync("settings:theme", Encoding.UTF8.GetBytes("dark-a"), new DistributedCacheEntryOptions());
        }

        using (var scopeB = provider.CreateScope())
        {
            scopeB.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext = new TestTenantContext(tenantB);
            var cacheB = scopeB.ServiceProvider.GetRequiredService<IDistributedCache>();
            var crossRead = await cacheB.GetAsync("settings:theme");
            crossRead.Should().BeNull();

            await cacheB.SetAsync("settings:theme", Encoding.UTF8.GetBytes("light-b"), new DistributedCacheEntryOptions());
        }

        using (var scopeA2 = provider.CreateScope())
        {
            scopeA2.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext = new TestTenantContext(tenantA);
            var cacheA = scopeA2.ServiceProvider.GetRequiredService<IDistributedCache>();
            var valueA = await cacheA.GetAsync("settings:theme");
            Encoding.UTF8.GetString(valueA!).Should().Be("dark-a");
        }

        // Verify exact partitioned key format in live Redis
        var db = _redis.GetDatabase();
        var rawA = await db.StringGetAsync($"t:{tenantA.Id.Value:N}:settings:theme");
        var rawB = await db.StringGetAsync($"t:{tenantB.Id.Value:N}:settings:theme");
        rawA.ToString().Should().Be("dark-a");
        rawB.ToString().Should().Be("light-b");
    }

    private sealed class RedisTestDistributedCache(IDatabase database) : IDistributedCache
    {
        public byte[]? Get(string key)
        {
            var value = database.StringGet(key);
            return value.IsNull ? null : (byte[]?)value;
        }

        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            var value = await database.StringGetAsync(key).ConfigureAwait(false);
            return value.IsNull ? null : (byte[]?)value;
        }

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            database.StringSet(key, value);
        }

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            return database.StringSetAsync(key, value);
        }

        public void Refresh(string key)
        {
        }

        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Remove(string key)
        {
            database.KeyDelete(key);
        }

        public Task RemoveAsync(string key, CancellationToken token = default) => database.KeyDeleteAsync(key);
    }
}
