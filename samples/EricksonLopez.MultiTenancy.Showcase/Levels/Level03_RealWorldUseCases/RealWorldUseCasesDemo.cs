// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Authentication;
using EricksonLopez.MultiTenancy.Dapper;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level03_RealWorldUseCases;

public static class RealWorldUseCasesDemo
{
    public static void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<DbConnection, FakeDbConnection>();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddPerTenantAuthentication<TenantInfo>();
        services.AddScoped<TenantCookieAuthenticationEvents<TenantInfo>>();
    }

    public static void MapEndpoints(WebApplication app)
    {
        var protectedGroup = app.MapGroup("/api/invoices")
            .RequireTenant();

        protectedGroup.MapGet("/", async (IInvoiceRepository repository, CancellationToken ct) =>
        {
            var invoices = await repository.GetAllAsync(ct);
            return Results.Ok(invoices);
        });

        protectedGroup.MapGet("/{id:guid}", async (Guid id, IInvoiceRepository repository, CancellationToken ct) =>
        {
            var invoice = await repository.GetByIdAsync(id, ct);
            return invoice is not null ? Results.Ok(invoice) : Results.NotFound();
        });

        protectedGroup.MapPost("/", async (Invoice newInvoice, IInvoiceRepository repository, ITenantContext tenantContext, CancellationToken ct) =>
        {
            var invoiceToCreate = newInvoice with
            {
                TenantId = tenantContext.RequiredTenant.Id
            };

            await repository.CreateAsync(invoiceToCreate, ct);
            return Results.Created($"/api/invoices/{invoiceToCreate.Id}", invoiceToCreate);
        });

        app.MapGet("/api/admin/tenant-summary", (ITenantContext tenantContext) =>
        {
            var tenant = tenantContext.RequiredTenant;
            return Results.Ok(new
            {
                Summary = $"Tenant summary for {tenant.Name}",
                Active = tenant.IsActive,
                Properties = tenant.Properties
            });
        }).RequireTenant();
    }

    public static async Task RunRealWorldDemoAsync(CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 3: Real-World Domain Scenarios ===");

        var acme = SeedTenants.CreateAcme();
        var tenantCtx = TenantContext.Create(acme, TenantResolutionSource.JwtClaim);
        using var fakeConn = new FakeDbConnection();
        var repo = new InvoiceRepository(fakeConn, tenantCtx);

        var invoice = new Invoice
        {
            TenantId = acme.Id,
            InvoiceNumber = "INV-2026-0001",
            Amount = 499.95m,
            Status = "Issued"
        };
        _ = await repo.CreateAsync(invoice, ct);
        _ = await repo.GetByIdAsync(invoice.Id, ct);

        // Multi-plane & company Dapper parameterization
        var mpContext = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(acme.Id, Guid.NewGuid(), branchId: Guid.NewGuid(), userId: Guid.NewGuid())
            .Build();

        var companyParams = mpContext.CreateCompanyParameters();
        var requiredCompanyBag = new DynamicParameters().WithRequiredCompany(mpContext);
        var multiPlaneParams = mpContext.CreateMultiPlaneParameters(requireCompany: true);
        var explicitMultiPlaneBag = new DynamicParameters().WithMultiPlaneContext(mpContext, requireCompany: true);

        // Cookie SigningIn + ValidatePrincipal events bound to active tenant
        var services = new ServiceCollection();
        services.AddMultiTenancy();
        await using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext = tenantCtx;

        var httpCtx = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var scheme = new AuthenticationScheme("Cookies", "Cookies", typeof(CookieAuthenticationHandler));
        var cookieOpts = new CookieAuthenticationOptions();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "alice")],
            "Cookies"));

        var events = new TenantCookieAuthenticationEvents<TenantInfo>("tenant_id", requireTenantClaim: true);
        var signingInCtx = new CookieSigningInContext(
            httpCtx,
            scheme,
            cookieOpts,
            principal,
            new AuthenticationProperties(),
            new CookieOptions());
        await events.SigningIn(signingInCtx);

        var validateCtx = new CookieValidatePrincipalContext(
            httpCtx,
            scheme,
            cookieOpts,
            new AuthenticationTicket(principal, "Cookies"));
        await events.ValidatePrincipal(validateCtx);

        Console.WriteLine($"Dapper params created ([{string.Join(", ", companyParams.ParameterNames)}], [{string.Join(", ", multiPlaneParams.ParameterNames)}], [{string.Join(", ", requiredCompanyBag.ParameterNames)}], [{string.Join(", ", explicitMultiPlaneBag.ParameterNames)}]); Cookie stamped & validated.");
    }
}
