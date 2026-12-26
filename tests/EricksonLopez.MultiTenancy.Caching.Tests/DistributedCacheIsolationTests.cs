// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Caching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.Caching.Tests;

public class DistributedCacheIsolationTests
{
    [Fact]
    public async Task KeyPartitioning_MultiTenantKeyCollisionIsolation_Succeeds()
    {
        // Arrange
        var memoryCacheOptions = Options.Create(new MemoryDistributedCacheOptions());
        var underlyingCache = new MemoryDistributedCache(memoryCacheOptions);

        var tenantIdA = new TenantId(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));
        var tenantIdB = new TenantId(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"));

        var tenantInfoA = Substitute.For<ITenantInfo>();
        tenantInfoA.Id.Returns(tenantIdA);
        tenantInfoA.IsActive.Returns(true);

        var tenantInfoB = Substitute.For<ITenantInfo>();
        tenantInfoB.Id.Returns(tenantIdB);
        tenantInfoB.IsActive.Returns(true);

        var tenantContextA = Substitute.For<ITenantContext>();
        tenantContextA.Tenant.Returns(tenantInfoA);
        tenantContextA.IsResolved.Returns(true);
        tenantContextA.RequiredTenant.Returns(tenantInfoA);

        var tenantContextB = Substitute.For<ITenantContext>();
        tenantContextB.Tenant.Returns(tenantInfoB);
        tenantContextB.IsResolved.Returns(true);
        tenantContextB.RequiredTenant.Returns(tenantInfoB);

        var accessor = Substitute.For<ITenantContextAccessor>();

        var decorator = new TenantDistributedCacheDecorator(underlyingCache, accessor);

        var commonLogicalKey = "user_settings_key";
        var payloadA = Encoding.UTF8.GetBytes("Settings for Tenant A");
        var payloadB = Encoding.UTF8.GetBytes("Settings for Tenant B");
        var entryOptions = new DistributedCacheEntryOptions();

        // Act: Tenant A sets data
        accessor.TenantContext.Returns(tenantContextA);
        await decorator.SetAsync(commonLogicalKey, payloadA, entryOptions);

        // Tenant B sets different data with identical logical key
        accessor.TenantContext.Returns(tenantContextB);
        await decorator.SetAsync(commonLogicalKey, payloadB, entryOptions);

        // Assert: Tenant A retrieves only Tenant A's data
        accessor.TenantContext.Returns(tenantContextA);
        var retrievedA = await decorator.GetAsync(commonLogicalKey);
        retrievedA.Should().NotBeNull();
        Encoding.UTF8.GetString(retrievedA!).Should().Be("Settings for Tenant A");

        // Tenant B retrieves only Tenant B's data
        accessor.TenantContext.Returns(tenantContextB);
        var retrievedB = await decorator.GetAsync(commonLogicalKey);
        retrievedB.Should().NotBeNull();
        Encoding.UTF8.GetString(retrievedB!).Should().Be("Settings for Tenant B");

        // Physical underlying cache verification: keys are isolated
        var physicalKeyA = $"t:{tenantIdA.Value:N}:{commonLogicalKey}";
        var physicalKeyB = $"t:{tenantIdB.Value:N}:{commonLogicalKey}";

        var rawA = await underlyingCache.GetAsync(physicalKeyA);
        var rawB = await underlyingCache.GetAsync(physicalKeyB);

        rawA.Should().BeEquivalentTo(payloadA);
        rawB.Should().BeEquivalentTo(payloadB);

        // Tenant A deletes its key; Tenant B is unaffected
        accessor.TenantContext.Returns(tenantContextA);
        await decorator.RemoveAsync(commonLogicalKey);

        (await decorator.GetAsync(commonLogicalKey)).Should().BeNull();

        accessor.TenantContext.Returns(tenantContextB);
        var postDeleteB = await decorator.GetAsync(commonLogicalKey);
        postDeleteB.Should().NotBeNull();
        Encoding.UTF8.GetString(postDeleteB!).Should().Be("Settings for Tenant B");
    }
}
