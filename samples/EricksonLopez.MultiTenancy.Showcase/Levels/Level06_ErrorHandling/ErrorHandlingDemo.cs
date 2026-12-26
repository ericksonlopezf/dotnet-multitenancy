// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.Features;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Testing;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level06_ErrorHandling;

public static class ErrorHandlingDemo
{
    public static async Task DemonstrateConflictDetectionAsync()
    {
        Console.WriteLine("--- Demonstrating Fail-Closed Resolution Conflict Detection (ADR-008) ---");

        var store = new FakeTenantStore([SeedTenants.CreateAcme(), SeedTenants.CreateGlobex()]);
        var accessor = new ScopedTenantContextAccessor();

        var strat1 = new FakeTenantResolutionStrategy(SeedTenants.AcmeId, "JwtClaims");
        var strat2 = new FakeTenantResolutionStrategy(SeedTenants.GlobexId, "Header");

        var middleware = new TenantResolutionMiddleware(
            next: _ => Task.CompletedTask,
            logger: NullLogger<TenantResolutionMiddleware>.Instance);

        var httpContext = new DefaultHttpContext();
        var strategies = new List<ITenantResolutionStrategy> { strat1, strat2 };

        try
        {
            await middleware.InvokeAsync(httpContext, strategies, store, accessor);
            throw new InvalidOperationException("Middleware should have thrown a conflict exception!");
        }
        catch (TenantResolutionConflictException ex)
        {
            Console.WriteLine($"[Expected Fail-Closed Security] Conflict caught: {ex.FirstStrategy}={ex.FirstTenantId} vs {ex.SecondStrategy}={ex.SecondTenantId}");
        }
    }

    public static void DemonstrateInactiveTenantHandling()
    {
        Console.WriteLine("--- Demonstrating Inactive/Suspended Tenant Handling ---");

        var inactiveTenant = SeedTenants.CreateInactiveTenant();
        var error = TenantErrors.Inactive(inactiveTenant.Id);
        Console.WriteLine($"Domain Error: Code='{error.Code}', Description='{error.Description}'");

        try
        {
            if (!inactiveTenant.IsActive)
            {
                throw new TenantInactiveException(inactiveTenant.Id, $"Tenant '{inactiveTenant.Name}' account is suspended.");
            }
        }
        catch (TenantInactiveException ex)
        {
            Console.WriteLine($"[Expected Inactive Exception] {ex.Message} (TenantId: {ex.TenantId})");
        }
    }

    public static void DemonstrateUnresolvedContextHandling()
    {
        Console.WriteLine("--- Demonstrating Unresolved Context Guard ---");

        ITenantContext context = TenantContext.Empty;
        Console.WriteLine($"IsResolved={context.IsResolved}, Source={context.Source}");

        try
        {
            _ = context.RequiredTenant;
        }
        catch (TenantNotFoundException ex)
        {
            Console.WriteLine($"[Expected Guard] RequiredTenant threw: {ex.Message}");
        }
    }

    public static async Task DemonstrateMultiPlaneValidationAndFeatureGateAsync(CancellationToken ct = default)
    {
        Console.WriteLine("--- Demonstrating MultiPlaneContextValidator & IFeatureGate ---");

        var valOpts = new MultiPlaneValidationOptions
        {
            RequireCompanyInTenantPlane = true,
            RequireCompanyInM2MPlane = true,
            RequireBackgroundForBootstrapPlane = true
        };

        // 1. Valid holding context passes Validate & ValidateRequiredPlane
        var validHolding = MultiPlaneExecutionContext.ForHoldingCompany(SeedTenants.AcmeId, Guid.NewGuid(), Guid.NewGuid());
        var okResult = MultiPlaneContextValidator.Validate(validHolding, valOpts);
        var planeOkResult = MultiPlaneContextValidator.ValidateRequiredPlane(validHolding, ExecutionPlane.Tenant, valOpts);

        // 2. Contaminated / mismatched plane fails closed with MultiPlaneErrors
        var controlCtx = MultiPlaneExecutionContext.ForControlPlane(Guid.NewGuid());
        var forbiddenResult = MultiPlaneContextValidator.ValidateRequiredPlane(controlCtx, ExecutionPlane.Tenant, valOpts);
        var explicitErr = MultiPlaneErrors.PlaneForbidden(ExecutionPlane.Control, ExecutionPlane.Tenant);

        // 3. Fail-closed IFeatureGate evaluation
        IFeatureGate gate = new FailClosedShowcaseFeatureGate([new FeatureFlag("invoices.e-invoicing")]);
        var enabled = await gate.IsEnabledAsync(new FeatureFlag("invoices.e-invoicing"), ct);
        var ensureOk = await gate.EnsureEnabledAsync(new FeatureFlag("invoices.e-invoicing"), ct);
        var ensureDenied = await gate.EnsureEnabledAsync(new FeatureFlag("analytics.experimental"), ct);

        Console.WriteLine($"Validator Ok={okResult.IsSuccess && planeOkResult.IsSuccess}, Forbidden={forbiddenResult.Error.Code} ({explicitErr.Code}), FeatureGate enabled={enabled}, EnsureOk={ensureOk.IsSuccess}, EnsureDenied={ensureDenied.IsFailure}");
    }

    public static async Task RunAllLevel6Async(CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 6: Fault Models, Error Handling & Recovery ===");
        await DemonstrateConflictDetectionAsync();
        DemonstrateInactiveTenantHandling();
        DemonstrateUnresolvedContextHandling();
        await DemonstrateMultiPlaneValidationAndFeatureGateAsync(ct);
    }

    private sealed class FailClosedShowcaseFeatureGate(HashSet<FeatureFlag> enabledFlags) : IFeatureGate
    {
        public ValueTask<bool> IsEnabledAsync(FeatureFlag feature, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(!feature.IsEmpty && enabledFlags.Contains(feature));

        public async ValueTask<EricksonLopez.Result.Result> EnsureEnabledAsync(FeatureFlag feature, CancellationToken cancellationToken = default) =>
            await IsEnabledAsync(feature, cancellationToken).ConfigureAwait(false)
                ? EricksonLopez.Result.Result.Success()
                : Error.Forbidden("FeatureGate.Disabled", $"Feature '{feature.Code}' is not enabled for the current tenant/company scope.");
    }
}
