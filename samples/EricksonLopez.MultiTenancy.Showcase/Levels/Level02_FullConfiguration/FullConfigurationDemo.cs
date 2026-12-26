// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.Authentication;
using EricksonLopez.MultiTenancy.Configuration;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Stores;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level02_FullConfiguration;

/// <summary>
/// Sample options class configured per-tenant.
/// </summary>
public class SampleTenantSettings
{
    public string DefaultCurrency { get; set; } = "USD";
    public int MaxUsers { get; set; } = 50;
}

public static class FullConfigurationDemo
{
    public static void ConfigureFullServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddMultiTenancy();

        // Multi-strategy resolution setup with all TenantResolutionMiddlewareOptions properties
        services.AddAspNetCoreMultiTenancy(options =>
        {
            options.FailOnStoreMiss = true;
            options.WriteProblemDetailsOnConflict = true;
            options.IncludeStrategyDetailsInConflictResponse = false;
            options.ValidateAuthenticatedPrincipalTenantClaim = true;
            options.RejectInactiveTenants = true;
            options.RequireTenant = false;
            options.AllowSuperAdminCrossTenantOverride = false;
            options.SuperAdminRole = "SuperAdmin";
            options.TenantClaimType = "tenant_id";
        });

        // Ephemeral cryptographic gateway secret generated at runtime (never hardcode secrets)
        var ephemeralGatewaySecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        services.AddInternalHeaderTenantResolution(ephemeralGatewaySecret);

        services.AddHostNameTenantStrategy(opts =>
        {
            opts.BaseDomain = "platform.example.com";
            opts.SubdomainIndexFromRight = 0;
            opts.ExtractionPattern = null;
            opts.ExcludedSubdomains.Add("www");
        });

        services.AddRouteTenantStrategy("tenantId");
        services.AddBasePathStrategy(segmentIndex: 0);
        services.AddStaticTenantStrategy(SeedTenants.AcmeId);
        services.AddDelegateTenantStrategy(_ =>
            ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.StrategyFailed("Delegate", "No delegate parameter"))));

        // Per-tenant isolated options — all 4 overloads
        services.AddPerTenantOptions<SampleTenantSettings, TenantInfo>();
        services.AddPerTenantOptions<SampleTenantSettings, TenantInfo>((settingsOptions, tenant) =>
        {
            settingsOptions.DefaultCurrency = tenant.Properties.TryGetValue("Currency", out var cur) ? cur : "USD";
            settingsOptions.MaxUsers = tenant.IsActive ? 100 : 0;
        });
        services.AddPerTenantOptions<SampleTenantSettings, TenantInfo>(cache =>
        {
            cache.MaxCapacity = 500;
            cache.ThrowOnMissingTenant = false;
        });
        services.AddPerTenantOptions<SampleTenantSettings, TenantInfo>(
            configureCache: cache => { cache.MaxCapacity = 1000; },
            configureOptions: (settingsOptions, tenant) => { settingsOptions.MaxUsers = 500; });

        // Per-tenant authentication — both overloads + IsolateCookieNamesPerTenant
        services.AddPerTenantAuthentication<TenantInfo>();
        services.AddPerTenantAuthentication<TenantInfo>(authOpts =>
        {
            authOpts.IsolateCookieNamesPerTenant = true;
            authOpts.DefaultSchemeSelector = tenant =>
                tenant.Properties.TryGetValue("AuthScheme", out var scheme) ? scheme : "Cookies";
        });

        // Configuration store
        services.AddConfigurationTenantStore<TenantInfo>(options =>
        {
            var section = configuration.GetSection("MultiTenancy:Tenants");
            var tenants = new List<TenantInfo>();
            foreach (var child in section.GetChildren())
            {
                if (TenantId.TryCreate(child["Id"], out var id) && child["Name"] is { Length: > 0 } name)
                {
                    tenants.Add(new TenantInfo(id, name, child["ConnectionString"], bool.TryParse(child["IsActive"], out var active) && active));
                }
            }

            options.Tenants = tenants;
        });

        // Memory Cache decorator
        services.AddMemoryCache();
        services.AddCachedTenantStore<TenantInfo>(options =>
        {
            options.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            options.SlidingExpiration = TimeSpan.FromMinutes(2);
            options.EnableNegativeCaching = true;
            options.NegativeCacheExpirationRelativeToNow = TimeSpan.FromSeconds(30);
            options.EntrySize = 1;
        });

        // Remote HTTP store (Native AOT JsonTypeInfo overload + default overload)
        services.AddHttpRemoteTenantStore<TenantInfo>(
            ShowcaseJsonContext.Default.TenantInfo,
            options =>
            {
                options.BaseAddress = new Uri("https://tenant-service.internal");
                options.EndpointTemplate = "/api/v1/tenants/{0}";
                options.IdentifierEndpointTemplate = "/api/v1/tenants/by-identifier/{0}";
                options.RequireHttps = true;
                options.Timeout = TimeSpan.FromSeconds(3);
            });
    }

    public static void MapConfigurationEndpoints(WebApplication app)
    {
        app.MapGet("/api/config/tenant-settings", (
            ITenantContext tenantContext,
            IOptionsMonitor<SampleTenantSettings> optionsMonitor) =>
        {
            if (!tenantContext.IsResolved)
            {
                return Results.BadRequest(new { Error = "Tenant must be resolved to read per-tenant settings." });
            }

            var settings = optionsMonitor.CurrentValue;
            return Results.Ok(new
            {
                TenantId = tenantContext.RequiredTenant.Id.ToString(),
                TenantName = tenantContext.RequiredTenant.Name,
                Settings = settings
            });
        });
    }

    public static async Task RunConfigurationVerificationAsync(CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 2: Full Configuration & AOT Serialization ===");

        var inMemConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MultiTenancy:Tenants:0:Id"] = SeedTenants.AcmeId.ToString(),
                ["MultiTenancy:Tenants:0:Name"] = "acme-corp",
                ["MultiTenancy:Tenants:0:IsActive"] = "true"
            })
            .Build();

        var services = new ServiceCollection();
        ConfigureFullServices(services, inMemConfig);

        // Also exercise the non-JsonTypeInfo AddHttpRemoteTenantStore overload on a separate collection
        var fallbackServices = new ServiceCollection();
        fallbackServices.AddHttpRemoteTenantStore<TenantInfo>(opts => opts.BaseAddress = new Uri("https://tenant-service.internal"));

        // Direct HttpRemoteTenantStore construction (both constructors) without network I/O
        using var dummyClient = new HttpClient();
        var remoteOpts = Microsoft.Extensions.Options.Options.Create(new HttpRemoteTenantStoreOptions
        {
            BaseAddress = new Uri("https://tenant-service.internal"),
            RequireHttps = true
        });
        _ = new HttpRemoteTenantStore<TenantInfo>(dummyClient, remoteOpts);
        _ = new HttpRemoteTenantStore<TenantInfo>(dummyClient, remoteOpts, ShowcaseJsonContext.Default.TenantInfo);

        // ConfigurationTenantStore lifecycle + Dispose()
        var cfgMonitor = new StaticOptionsMonitor<MultiTenancyOptions<TenantInfo>>(
            new MultiTenancyOptions<TenantInfo> { Tenants = [SeedTenants.CreateAcme()] });
        using var cfgStore = new ConfigurationTenantStore<TenantInfo>(cfgMonitor);
        var cfgRes = await cfgStore.GetTenantByIdentifierAsync("acme-corp", ct);
        if (cfgRes.IsFailure)
        {
            throw new InvalidOperationException("ConfigurationTenantStore lookup failed.");
        }

        // Native AOT JSON serialization of TenantInfo & SampleTenantSettings
        var acmeJson = JsonSerializer.Serialize(SeedTenants.CreateAcme(), ShowcaseJsonContext.Default.TenantInfo);
        var settingsJson = JsonSerializer.Serialize(new SampleTenantSettings { DefaultCurrency = "EUR", MaxUsers = 250 }, ShowcaseJsonContext.Default.SampleTenantSettings);
        Console.WriteLine($"Configured AOT TenantInfo bytes={acmeJson.Length}, Settings bytes={settingsJson.Length}");
    }

    private sealed class StaticOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T>
    {
        public T CurrentValue => currentValue;
        public T Get(string? name) => currentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
