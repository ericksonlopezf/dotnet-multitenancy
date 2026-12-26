// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level01_QuickStart;

public static class QuickStartDemo
{
    public static void ConfigureServices(IServiceCollection services)
    {
        services.AddMultiTenancy();
        services.AddAspNetCoreMultiTenancy();

        // Register and seed an in-memory tenant store (Action<InMemoryTenantStore<TTenant>> overload)
        services.AddInMemoryTenantStore<TenantInfo>(store =>
        {
            store.AddOrUpdate(SeedTenants.CreateAcme());
            store.AddOrUpdate(SeedTenants.CreateGlobex());
        });
    }

    public static void ConfigureApp(WebApplication app)
    {
        app.MapGet("/api/quickstart/current-tenant", (ITenantContext tenantContext) =>
        {
            if (!tenantContext.IsResolved)
            {
                return Results.Ok(new
                {
                    Status = "Unresolved",
                    Message = "No tenant resolved for this request."
                });
            }

            var tenant = tenantContext.RequiredTenant;
            return Results.Ok(new
            {
                Status = "Resolved",
                TenantId = tenant.Id.ToString(),
                TenantName = tenant.Name,
                ResolutionSource = tenantContext.Source.ToString(),
                IsActive = tenant.IsActive
            });
        });
    }

    /// <summary>
    /// Executes an isolated Quick Start DI + scoped context verification run.
    /// </summary>
    public static async Task RunQuickStartAsync(CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 1: Quick Start ===");

        var services = new ServiceCollection();
        ConfigureServices(services);

        // Also verify collection-seeding overload of AddInMemoryTenantStore<TTenant>
        var collectionServices = new ServiceCollection();
        collectionServices.AddMultiTenancy();
        collectionServices.AddInMemoryTenantStore([SeedTenants.CreateAcme(), SeedTenants.CreateGlobex()]);

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var store = scope.ServiceProvider.GetRequiredService<ITenantStore>();
        var lookupResult = await store.GetTenantAsync(SeedTenants.AcmeId, ct);
        if (lookupResult.IsFailure)
        {
            throw new InvalidOperationException("QuickStart store failed to resolve Acme.");
        }

        var accessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
        accessor.TenantContext = TenantContext.Create(lookupResult.Value, TenantResolutionSource.JwtClaim);

        var resolvedContext = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        Console.WriteLine($"QuickStart resolved tenant '{resolvedContext.RequiredTenant.Name}' via {resolvedContext.Source}.");
    }
}
