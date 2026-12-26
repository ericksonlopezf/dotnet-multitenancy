// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Jobs;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level05_BackgroundProcessing;

public static class BackgroundProcessingDemo
{
    /// <summary>
    /// Service executing background work within an isolated tenant scope.
    /// </summary>
    public class TenantJobProcessor
    {
        private readonly ITenantScopeFactory _scopeFactory;
        private readonly ITenantStore _tenantStore;
        private readonly ILogger<TenantJobProcessor> _logger;

        public TenantJobProcessor(
            ITenantScopeFactory scopeFactory,
            ITenantStore tenantStore,
            ILogger<TenantJobProcessor> logger)
        {
            _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
            _tenantStore = tenantStore ?? throw new ArgumentNullException(nameof(tenantStore));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<int> ProcessInvoicesForTenantAsync(TenantId tenantId, CancellationToken ct = default)
        {
            var storeResult = await _tenantStore.GetTenantAsync(tenantId, ct);
            if (!storeResult.IsSuccess)
            {
                throw new TenantNotFoundException($"Cannot process job: Tenant '{tenantId}' not found.");
            }

            var tenant = storeResult.Value;
            await using var scope = _scopeFactory.CreateScope(tenant, TenantResolutionSource.BackgroundJob);

            var tenantContext = scope.TenantContext;
            var invoiceRepository = scope.ServiceProvider.GetRequiredService<IInvoiceRepository>();

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation(
                    "Processing background job for tenant '{TenantName}' (ID: {TenantId}, Source: {Source})",
                    tenant.Name,
                    tenant.Id,
                    tenantContext.Source);
            }

            var invoices = await invoiceRepository.GetAllAsync(ct);
            int count = 0;
            foreach (var _ in invoices)
            {
                count++;
            }

            return count;
        }
    }

    /// <summary>
    /// Sample discovery service enumerating active (TenantId, CompanyId) pairs for 1:N Holding batch jobs.
    /// </summary>
    public sealed class ShowcaseCompanyDiscoveryService : ITenantCompanyDiscoveryService
    {
        public Task<IReadOnlyList<TenantCompanyScope>> GetActiveCompaniesAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyList<TenantCompanyScope> scopes =
            [
                new TenantCompanyScope(SeedTenants.AcmeId, Guid.NewGuid()),
                new TenantCompanyScope(SeedTenants.GlobexId, Guid.NewGuid())
            ];
            return Task.FromResult(scopes);
        }
    }

    public static void DemonstrateAmbientContextAndMessageResolution()
    {
        Console.WriteLine("--- Demonstrating AmbientTenantContextHolder & AmbientMultiPlaneContextAccessor ---");

        ITenantContext? initialCurrent = AmbientTenantContextHolder.Current;
        Console.WriteLine($"Before scope: AmbientTenantContextHolder.Current is null = {initialCurrent is null}");

        var tenantInfo = SeedTenants.CreateAcme();
        ITenantContext messageContext = TenantContext.Create(tenantInfo, TenantResolutionSource.MessageMetadata);

        using (AmbientTenantContextHolder.SetCurrentScoped(messageContext))
        {
            ITenantContext? current = AmbientTenantContextHolder.Current;
            Console.WriteLine($"Inside scope: Current tenant = '{current?.Tenant?.Name}', Source = {current?.Source}");
        }

        // Exercise all MultiPlaneExecutionContext factory methods & AmbientMultiPlaneContextAccessor.BeginScope
        var planeAccessor = new AmbientMultiPlaneContextAccessor();
        var controlCtx = MultiPlaneExecutionContext.ForControlPlane(operatorUserId: Guid.NewGuid(), isBackgroundExecution: true);
        var tenantCtx = MultiPlaneExecutionContext.ForTenant(SeedTenants.AcmeId, userId: Guid.NewGuid());
        var holdingCtx = MultiPlaneExecutionContext.ForHoldingCompany(SeedTenants.AcmeId, Guid.NewGuid());
        var m2mCtx = MultiPlaneExecutionContext.ForM2M(SeedTenants.AcmeId, Guid.NewGuid());
        var bootstrapCtx = MultiPlaneExecutionContext.ForBootstrap("bootstrap-001");
        var unauthCtx = MultiPlaneExecutionContext.Unauthenticated("trace-001");

        using (planeAccessor.BeginScope(controlCtx))
        {
            using (planeAccessor.BeginScope(holdingCtx))
            {
                Console.WriteLine($"Nested MultiPlane scope: Plane={planeAccessor.Current.Plane}, Company={planeAccessor.Current.CompanyId}");
            }

            Console.WriteLine($"Restored outer MultiPlane scope: Plane={planeAccessor.Current.Plane}");
        }

        Console.WriteLine($"Factory samples: Tenant={tenantCtx.Plane}, M2M={m2mCtx.Plane}, Bootstrap={bootstrapCtx.Plane}, Unauth={unauthCtx.Plane}");
    }

    public static async Task RunBackgroundProcessingDemoAsync(CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 5: Background Processing & 1:N Holding Job Execution ===");

        DemonstrateAmbientContextAndMessageResolution();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMultiTenancy();
        services.AddInMemoryTenantStore<TenantInfo>(store =>
        {
            store.AddOrUpdate(SeedTenants.CreateAcme());
            store.AddOrUpdate(SeedTenants.CreateGlobex());
        });
        services.AddScoped<DbConnection, FakeDbConnection>();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<TenantJobProcessor>();
        services.AddMultiTenantJobExecutor<ShowcaseCompanyDiscoveryService>();

        await using var sp = services.BuildServiceProvider();

        // 1. Single-tenant background job processor via ITenantScopeFactory
        using (var jobScope = sp.CreateScope())
        {
            var processor = jobScope.ServiceProvider.GetRequiredService<TenantJobProcessor>();
            _ = await processor.ProcessInvoicesForTenantAsync(SeedTenants.AcmeId, ct);
        }

        // 2. 1:N Holding MultiTenantJobExecutor (Control Plane + Per-Company Isolated Scopes)
        var executor = sp.GetRequiredService<IMultiTenantJobExecutor>();
        await executor.ExecuteInControlPlaneAsync(
            "catalog-sync",
            (planeSp, _) =>
            {
                var mp = planeSp.GetRequiredService<IMultiPlaneContext>();
                if (mp.Plane != ExecutionPlane.Control)
                {
                    throw new InvalidOperationException("Expected Control execution plane.");
                }
                return Task.CompletedTask;
            },
            ct);

        var processedCompanies = await executor.ForEachActiveCompanyAsync(
            "nightly-reconciliation",
            (companyScope, companySp, token) =>
            {
                var mp = companySp.GetRequiredService<IMultiPlaneContext>();
                var emptyScope = new TenantCompanyScope();
                var isSame = companyScope == emptyScope;
                var isDiff = companyScope != emptyScope;
                Console.WriteLine($"Executed isolated company job: Tenant={companyScope.TenantId}, Company={companyScope.CompanyId}, Plane={mp.Plane}, Same={isSame}, Diff={isDiff}");
                return Task.CompletedTask;
            },
            ct);

        Console.WriteLine($"MultiTenantJobExecutor completed {processedCompanies} active company scopes.");
    }
}
