// Copyright © Erickson Lopez. MIT License.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Caching;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Sqlite;
using EricksonLopez.MultiTenancy.Stores;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level07_Scalability;

public static class ScalabilityDemo
{
    public static void DemonstrateDatabasePerTenant()
    {
        Console.WriteLine("--- Demonstrating SQLite Database-per-Tenant Factory ---");

        var tempDir = Path.Combine(Path.GetTempPath(), "elmt-db-per-tenant-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var template = $"Data Source={Path.Combine(tempDir, "{TenantId}_{Name}.db")};Pooling=False";
            ISqliteTenantConnectionFactory factory = new SqliteTenantConnectionFactory(template);

            var acme = new TenantInfo(SeedTenants.AcmeId, "acme-corp", connectionString: null, isActive: true);
            var globex = new TenantInfo(SeedTenants.GlobexId, "globex", connectionString: null, isActive: true);
            string acmeConnStr = factory.BuildConnectionString(acme);
            string globexConnStr = factory.BuildConnectionString(globex);

            using var conn = factory.CreateConnection(acme);
            Console.WriteLine($"Acme Connection String: {acmeConnStr}");
            Console.WriteLine($"Globex Connection String: {globexConnStr}");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    public static async Task DemonstrateCachedStoreAsync(CancellationToken ct = default)
    {
        Console.WriteLine("--- Demonstrating CachedTenantStore Decorator & Invalidation ---");

        var acme = SeedTenants.CreateAcme();
        var underlyingStore = new InMemoryTenantStore<TenantInfo>([acme], maxCapacity: 100);
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var options = Microsoft.Extensions.Options.Options.Create(new CachedTenantStoreOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5),
            SlidingExpiration = TimeSpan.FromMinutes(1),
            EnableNegativeCaching = true,
            NegativeCacheExpirationRelativeToNow = TimeSpan.FromSeconds(15),
            EntrySize = null
        });

        var cachedStore = new CachedTenantStore<TenantInfo>(underlyingStore, memoryCache, options);

        var result1 = await cachedStore.GetTenantAsync(SeedTenants.AcmeId, ct);
        var result2 = await cachedStore.GetTenantByIdentifierAsync(acme.Name, ct);
        Console.WriteLine($"Cached lookup: ById={result1.IsSuccess}, ByName={result2.IsSuccess}");

        // Explicit cache invalidation (by TenantId and by identifier)
        cachedStore.Invalidate(SeedTenants.AcmeId);
        cachedStore.InvalidateByIdentifier(acme.Name);

        var streamCount = 0;
        await foreach (var _ in cachedStore.GetAllStreamAsync(ct))
        {
            streamCount++;
        }
        Console.WriteLine($"Post-invalidation stream count: {streamCount}");
    }

    public static async Task DemonstrateDistributedCachePartitioningAsync(CancellationToken ct = default)
    {
        Console.WriteLine("--- Demonstrating TenantDistributedCacheDecorator ---");

        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        services.AddMultiTenancy();
        services.AddTenantDistributedCache();

        await using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext =
            TenantContext.Create(SeedTenants.CreateAcme());

        var cache = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        var entryOpts = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) };

        await cache.SetAsync("catalog:featured", [0x10, 0x20], entryOpts, ct);
        var bytes = await cache.GetAsync("catalog:featured", ct);
        await cache.RefreshAsync("catalog:featured", ct);
        await cache.RemoveAsync("catalog:featured", ct);

        Console.WriteLine($"DistributedCache partitioned roundtrip bytes={bytes?.Length ?? 0}");
    }

    public static async Task RunAllLevel7Async(CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 7: High-Throughput & Scalability ===");
        DemonstrateDatabasePerTenant();
        await DemonstrateCachedStoreAsync(ct);
        await DemonstrateDistributedCachePartitioningAsync(ct);
    }
}
