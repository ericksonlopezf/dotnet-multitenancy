// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.OpenTelemetry;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Testing;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level10_EnterpriseArchitecture;

public static class EnterpriseArchitectureDemo
{
    public class OrderProcessingService
    {
        private readonly IInvoiceRepository _repository;
        private readonly ITenantContext _tenantContext;
        private readonly ITenantTraceEnricher _traceEnricher;

        public OrderProcessingService(
            IInvoiceRepository repository,
            ITenantContext tenantContext,
            ITenantTraceEnricher traceEnricher)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _tenantContext = tenantContext ?? throw new ArgumentNullException(nameof(tenantContext));
            _traceEnricher = traceEnricher ?? throw new ArgumentNullException(nameof(traceEnricher));
        }

        public async Task<Invoice> ProcessOrderAsync(decimal amount, CancellationToken ct = default)
        {
            _traceEnricher.Enrich(_tenantContext);
            var tenant = _tenantContext.RequiredTenant;

            var invoice = new Invoice
            {
                TenantId = tenant.Id,
                InvoiceNumber = $"INV-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString()[..6]}",
                Amount = amount,
                IssuedAtUtc = DateTime.UtcNow,
                Status = "Confirmed"
            };

            await _repository.CreateAsync(invoice, ct);
            return invoice;
        }
    }

    public static async Task RunEnterpriseTestHarnessAsync(CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 10: Enterprise Reference Architecture & Testing Harnesses ===");

        // 1. Fluent TenantContextBuilder + OrderProcessingService
        var testContext = new TenantContextBuilder()
            .WithId(Guid.NewGuid())
            .WithName("enterprise-sandbox")
            .WithActive(true)
            .WithProperty("Compliance", "SOC2")
            .WithSource(TenantResolutionSource.ExplicitScope)
            .BuildContext();

        using var fakeConn = new FakeDbConnection();
        var repository = new InvoiceRepository(fakeConn, testContext);
        var enricher = new TenantTraceEnricher();

        var service = new OrderProcessingService(repository, testContext, enricher);
        var createdInvoice = await service.ProcessOrderAsync(1499.99m, ct);
        Console.WriteLine($"Order processed: Invoice={createdInvoice.InvoiceNumber}, TenantId={createdInvoice.TenantId}");

        // 2. TestTenantContext.Create & Reset
        var quickContext = TestTenantContext.Create(tenantName: "quick-test-tenant");
        Console.WriteLine($"Quick context tenant: {quickContext.RequiredTenant.Name} (IsResolved={quickContext.IsResolved})");
        quickContext.Reset();
        Console.WriteLine($"After reset: IsResolved={quickContext.IsResolved}, Source={quickContext.Source}");

        // 3. PlatformAdminContext
        var adminCtx = new PlatformAdminContext(isPlatformAdmin: true, auditReason: "Scheduled maintenance sweep");
        IPlatformAdminContext nonAdmin = PlatformAdminContext.None;
        Console.WriteLine($"PlatformAdmin={adminCtx.IsPlatformAdmin}, None={nonAdmin.IsPlatformAdmin}");

        // 4. MultiPlaneContextBuilder (all 5 planes + modifiers) & TestMultiPlaneContext (BeginScope/Current/Reset)
        var companyId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var spId = Guid.NewGuid();

        var controlBuilt = new MultiPlaneContextBuilder().AsControlPlane(Guid.NewGuid()).WithCorrelationId("ctrl-1").AsBackgroundExecution(true).Build();
        var tenantBuilt = new MultiPlaneContextBuilder().AsTenantPlane(SeedTenants.AcmeId).WithCompanyId(companyId).WithBranchId(branchId).Build();
        var holdingBuilt = new MultiPlaneContextBuilder().AsHoldingCompanyPlane(SeedTenants.AcmeId, companyId, branchId).Build();
        var m2mBuilt = new MultiPlaneContextBuilder().AsM2MPlane(SeedTenants.AcmeId, spId, companyId).Build();
        var bootstrapBuilt = new MultiPlaneContextBuilder().AsBootstrapPlane().Build();
        var unauthBuilt = new MultiPlaneContextBuilder().AsUnauthenticated().Build();

        using (tenantBuilt.BeginScope(holdingBuilt))
        {
            Console.WriteLine($"TestMultiPlaneContext active scope plane={tenantBuilt.Current.Plane}, Company={tenantBuilt.Current.CompanyId}");
        }

        tenantBuilt.Reset();
        Console.WriteLine($"MultiPlaneContextBuilder verified: Control={controlBuilt.Plane}, M2M={m2mBuilt.Plane}, Bootstrap={bootstrapBuilt.Plane}, UnauthAuth={unauthBuilt.IsAuthenticated}");

        // 5. MultiPlanePostgresContainerFixture (least-privilege app_user provisioning & connection string rewrite)
        var bootstrapSql = MultiPlanePostgresContainerFixture.BuildLeastPrivilegeRoleBootstrapSql("app_user", "DemoRuntimePass!2026", ["public"]);
        var runtimeConnStr = MultiPlanePostgresContainerFixture.BuildRuntimeConnectionString(
            "Host=localhost;Database=enterprise;Username=migration_owner;Password=OwnerPass!2026",
            "app_user",
            "DemoRuntimePass!2026");

        await using var fixture = new MultiPlanePostgresContainerFixture(
            "Host=localhost;Database=enterprise;Username=migration_owner;Password=OwnerPass!2026",
            "app_user",
            "DemoRuntimePass!2026",
            _ => ValueTask.CompletedTask);

        using var adminFakeConn = new FakeDbConnection();
        await fixture.ProvisionLeastPrivilegeRoleAsync(adminFakeConn, ["public"], ct);
        Console.WriteLine($"Least-privilege fixture verified: AppRole={fixture.AppRoleName}, BootstrapSqlLen={bootstrapSql.Length}, RuntimeConnStrReady={!string.IsNullOrEmpty(runtimeConnStr)}");
    }
}
