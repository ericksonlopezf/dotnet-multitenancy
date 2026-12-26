// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.Features;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Testing;
using EricksonLopez.Result;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level08_Customization;

/// <summary>
/// Custom enterprise tenant metadata contract and implementation.
/// </summary>
public record CustomEnterpriseTenant : ITenantInfo
{
    public TenantId Id { get; init; } = TenantId.NewId();
    public string Name { get; init; } = string.Empty;
    public string? ConnectionString { get; init; }
    public bool IsActive { get; init; } = true;
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();

    public string SubscriptionPlan { get; init; } = "EnterprisePlus";
    public int MaxConcurrentConnections { get; init; } = 500;
    public string SsoMetadataUrl { get; init; } = string.Empty;
}

/// <summary>
/// Custom resolution strategy reading from a custom API key protocol.
/// </summary>
public class CustomApiKeyTenantResolutionStrategy : ITenantResolutionStrategy
{
    private readonly string _apiKey;

    public string StrategyName => "CustomApiKey";
    public TenantResolutionSource Source => TenantResolutionSource.Header;

    public CustomApiKeyTenantResolutionStrategy(string apiKey)
    {
        _apiKey = apiKey;
    }

    public ValueTask<Result<TenantId>> ResolveTenantIdAsync(CancellationToken cancellationToken = default)
    {
        if (_apiKey == "demo-api-key-acme")
        {
            return ValueTask.FromResult(Result<TenantId>.Success(SeedTenants.AcmeId));
        }

        return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, "Invalid API key")));
    }
}

/// <summary>
/// Custom strongly-typed tenant lookup store implementation.
/// </summary>
public sealed class CustomEnterpriseTenantStore : ITenantLookupStore<CustomEnterpriseTenant>
{
    private readonly Dictionary<TenantId, CustomEnterpriseTenant> _byId = new();

    public CustomEnterpriseTenantStore(IEnumerable<CustomEnterpriseTenant> tenants)
    {
        foreach (var t in tenants)
        {
            _byId[t.Id] = t;
        }
    }

    public Task<Result<CustomEnterpriseTenant>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_byId.TryGetValue(tenantId, out var t)
            ? Result<CustomEnterpriseTenant>.Success(t)
            : Result<CustomEnterpriseTenant>.Failure(TenantErrors.NotFound(tenantId)));

    public Task<Result<CustomEnterpriseTenant>> GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken = default)
    {
        foreach (var t in _byId.Values)
        {
            if (string.Equals(t.Name, identifier, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(Result<CustomEnterpriseTenant>.Success(t));
            }
        }

        return Task.FromResult(Result<CustomEnterpriseTenant>.Failure(TenantErrors.Unresolved));
    }

    public async IAsyncEnumerable<CustomEnterpriseTenant> GetAllStreamAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var t in _byId.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return t;
        }

        await Task.CompletedTask;
    }

    async Task<Result<ITenantInfo>> ITenantStore.GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        var r = await GetTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return r.IsSuccess ? Result<ITenantInfo>.Success(r.Value) : Result<ITenantInfo>.Failure(r.Error);
    }

    async Task<Result<ITenantInfo>> ITenantLookupStore.GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken)
    {
        var r = await GetTenantByIdentifierAsync(identifier, cancellationToken).ConfigureAwait(false);
        return r.IsSuccess ? Result<ITenantInfo>.Success(r.Value) : Result<ITenantInfo>.Failure(r.Error);
    }

    async IAsyncEnumerable<ITenantInfo> ITenantStore.GetAllStreamAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var t in GetAllStreamAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return t;
        }
    }
}

/// <summary>
/// Custom branch scope validator for 1:N Holding authorization.
/// </summary>
public sealed class CustomBranchScopeValidator(HashSet<Guid> authorizedBranches) : IBranchScopeValidator
{
    public ValueTask<bool> IsBranchAuthorizedAsync(
        TenantId tenantId,
        Guid? companyId,
        Guid branchId,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(!tenantId.IsEmpty && companyId.HasValue && authorizedBranches.Contains(branchId));
}

public static class CustomizationDemo
{
    public static void ConfigureCustomServices(IServiceCollection services)
    {
        services.AddMultiTenancy<CustomEnterpriseTenant>();

        var enterpriseTenant = new CustomEnterpriseTenant
        {
            Id = SeedTenants.AcmeId,
            Name = "acme-enterprise",
            SubscriptionPlan = "MissionCritical",
            MaxConcurrentConnections = 1000,
            SsoMetadataUrl = "https://sso.acme.example/saml2"
        };

        var customStore = new CustomEnterpriseTenantStore([enterpriseTenant]);
        services.AddSingleton<ITenantStore<CustomEnterpriseTenant>>(customStore);
        services.AddSingleton<ITenantStore>(customStore);
        services.AddSingleton<ITenantLookupStore<CustomEnterpriseTenant>>(customStore);
        services.AddSingleton<ITenantLookupStore>(customStore);
        services.AddSingleton<ITenantResolutionStrategy>(new CustomApiKeyTenantResolutionStrategy("demo-api-key-acme"));
        services.AddSingleton<IBranchScopeValidator>(new CustomBranchScopeValidator([]));
        services.AddScoped<IPostgreSqlTenantSessionContext>(_ => new PostgreSqlTenantSessionContext());
    }

    public static void DemonstrateTypedContext(ITenantContext<CustomEnterpriseTenant> typedContext)
    {
        if (typedContext.IsResolved)
        {
            var customTenant = typedContext.Tenant;
            Console.WriteLine($"Typed Tenant Resolved: Plan={customTenant?.SubscriptionPlan}, MaxConns={customTenant?.MaxConcurrentConnections}");
        }
    }

    public static async Task RunAllLevel8Async(CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 8: Custom Extensibility & Seam Replacement ===");

        var services = new ServiceCollection();
        ConfigureCustomServices(services);

        await using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        var strategy = scope.ServiceProvider.GetRequiredService<ITenantResolutionStrategy>();
        var resolvedId = await strategy.ResolveTenantIdAsync(ct);

        var typedStore = scope.ServiceProvider.GetRequiredService<ITenantLookupStore<CustomEnterpriseTenant>>();
        var tenantRes = await typedStore.GetTenantAsync(resolvedId.Value, ct);

        var accessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
        accessor.TenantContext = new TenantContext<CustomEnterpriseTenant>(tenantRes.Value, strategy.Source);

        var typedContext = scope.ServiceProvider.GetRequiredService<ITenantContext<CustomEnterpriseTenant>>();
        var directTenant = scope.ServiceProvider.GetRequiredService<CustomEnterpriseTenant>();
        DemonstrateTypedContext(typedContext);

        // Verify TenantContext<TTenant>.Empty sentinel and IBranchScopeValidator seam
        var emptyTyped = TenantContext<CustomEnterpriseTenant>.Empty;
        var branchValidator = scope.ServiceProvider.GetRequiredService<IBranchScopeValidator>();
        var allowed = await branchValidator.IsBranchAuthorizedAsync(directTenant.Id, Guid.NewGuid(), Guid.NewGuid(), ct);

        using var fakeConn = new FakeDbConnection();
        var pgSession = scope.ServiceProvider.GetRequiredService<IPostgreSqlTenantSessionContext>();
        await pgSession.SetSessionContextAsync(fakeConn, directTenant.Id.Value, cancellationToken: ct);
        await pgSession.ResetSessionContextAsync(fakeConn, cancellationToken: ct);

        Console.WriteLine($"Custom seams verified: DirectTenant={directTenant.Name}, EmptyTypedResolved={emptyTyped.IsResolved}, BranchAuthorized={allowed}");
    }
}
