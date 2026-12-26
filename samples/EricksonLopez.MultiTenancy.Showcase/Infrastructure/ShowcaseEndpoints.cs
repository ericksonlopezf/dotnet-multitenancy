// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level00_Conceptual;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level04_AdvancedIntegration;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level05_BackgroundProcessing;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level06_ErrorHandling;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level07_Scalability;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level09_Observability;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level10_EnterpriseArchitecture;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace EricksonLopez.MultiTenancy.Showcase.Infrastructure;

public static class ShowcaseEndpoints
{
    public static void MapShowcaseRoutes(this WebApplication app)
    {
        var showcase = app.MapGroup("/api/showcase");

        showcase.MapGet("/info", () => Results.Ok(new
        {
            Project = "EricksonLopez.MultiTenancy Showcase",
            Version = "3.0.0",
            Description = "Official reference implementation, executable cookbook, and learning curriculum for EricksonLopez.MultiTenancy.",
            Levels = new[]
            {
                "Level 00: Conceptual Foundation (TenantId, ExecutionPlane, FeatureFlag, AOT JSON)",
                "Level 01: Quick Start (Minimal API setup, DI, Middleware)",
                "Level 02: Full Configuration (Multi-strategy, per-tenant options, cached/remote/config stores)",
                "Level 03: Real World Use Cases (Dapper repository, Multi-Plane params, RequireTenant, Cookie auth)",
                "Level 04: Advanced Integration (6 dialects, 5-Plane & Unified RLS, SignalR, ELMT001-ELMT004)",
                "Level 05: Background Processing (ITenantScopeFactory, AmbientMultiPlaneContextAccessor, MultiTenantJobExecutor)",
                "Level 06: Error Handling (ADR-008 conflict detection, MultiPlaneContextValidator, IFeatureGate)",
                "Level 07: Scalability (SQLite DB-per-tenant, CachedTenantStore invalidation, TenantDistributedCacheDecorator)",
                "Level 08: Customization (Strongly-typed tenant models, custom stores, strategies, validators)",
                "Level 09: Observability (OpenTelemetry ActivitySource, Metrics, Baggage, HealthChecks)",
                "Level 10: Enterprise Architecture (4-layer Defense-in-Depth, MultiPlaneContextBuilder, ContainerFixture)",
                "Level 11: Comprehensive API Coverage Gate (All 16 packages verified end-to-end)"
            }
        }));

        showcase.MapGet("/levels/level0", () =>
        {
            ConceptualOverview.RunConceptualExamples();
            return Results.Ok(new { Status = "Completed", Level = 0, Description = "Check server stdout for conceptual overview." });
        });

        showcase.MapGet("/levels/level4/postgresql", async (ITenantContext tenantContext, CancellationToken ct) =>
        {
            using var fakeConn = new FakeDbConnection();
            await AdvancedIntegrationDemo.ExecutePostgreSqlRlsWorkflowAsync(fakeConn, tenantContext, ct);
            return Results.Ok(new { Status = "Success", Dialect = "PostgreSQL RLS SET LOCAL", Commands = fakeConn.Commands.Count });
        }).RequireTenant();

        showcase.MapGet("/levels/level4/sqlserver", async (ITenantContext tenantContext, CancellationToken ct) =>
        {
            using var fakeConn = new FakeDbConnection();
            await AdvancedIntegrationDemo.ExecuteSqlServerSessionContextWorkflowAsync(fakeConn, tenantContext, ct);
            return Results.Ok(new { Status = "Success", Dialect = "SQL Server SESSION_CONTEXT", Commands = fakeConn.Commands.Count });
        }).RequireTenant();

        showcase.MapGet("/levels/level4/mysql", async (ITenantContext tenantContext, CancellationToken ct) =>
        {
            using var fakeConn = new FakeDbConnection();
            await AdvancedIntegrationDemo.ExecuteMySqlSessionVariableWorkflowAsync(fakeConn, tenantContext, ct);
            return Results.Ok(new { Status = "Success", Dialect = "MySQL Session Variable", Commands = fakeConn.Commands.Count });
        }).RequireTenant();

        showcase.MapGet("/levels/level4/oracle", async (ITenantContext tenantContext, CancellationToken ct) =>
        {
            using var fakeConn = new FakeDbConnection();
            await AdvancedIntegrationDemo.ExecuteOracleVpdWorkflowAsync(fakeConn, tenantContext, ct);
            return Results.Ok(new { Status = "Success", Dialect = "Oracle VPD DBMS_SESSION", Commands = fakeConn.Commands.Count });
        }).RequireTenant();

        showcase.MapGet("/levels/level4/sqlite", async (ITenantContext tenantContext, CancellationToken ct) =>
        {
            using var fakeConn = new FakeDbConnection();
            await AdvancedIntegrationDemo.ExecuteSqliteWorkflowAsync(fakeConn, tenantContext, ct);
            return Results.Ok(new { Status = "Success", Dialect = "SQLite Temp Table Isolation", Commands = fakeConn.Commands.Count });
        }).RequireTenant();

        showcase.MapPost("/levels/level5/background-job", async (
            BackgroundProcessingDemo.TenantJobProcessor processor,
            ITenantContext tenantContext,
            CancellationToken ct) =>
        {
            var tenant = tenantContext.RequiredTenant;
            int count = await processor.ProcessInvoicesForTenantAsync(tenant.Id, ct);
            return Results.Ok(new { Status = "Processed", Tenant = tenant.Name, InvoicesHandled = count });
        }).RequireTenant();

        showcase.MapGet("/levels/level6/conflicts", async () =>
        {
            await ErrorHandlingDemo.DemonstrateConflictDetectionAsync();
            ErrorHandlingDemo.DemonstrateInactiveTenantHandling();
            ErrorHandlingDemo.DemonstrateUnresolvedContextHandling();
            return Results.Ok(new { Status = "Completed", Description = "Fail-closed conflict detection and tenant guards demonstrated." });
        });

        showcase.MapGet("/levels/level7/scalability", async () =>
        {
            ScalabilityDemo.DemonstrateDatabasePerTenant();
            await ScalabilityDemo.DemonstrateCachedStoreAsync();
            return Results.Ok(new { Status = "Completed", Description = "SQLite Database-per-tenant and CachedTenantStore demonstrated." });
        });

        showcase.MapGet("/levels/level9/telemetry", (ITenantContext tenantContext) =>
        {
            ObservabilityDemo.DemonstrateTelemetryWorkflow(tenantContext);
            return Results.Ok(new { Status = "Completed", Description = "OpenTelemetry Activity and Metrics recorded." });
        });

        showcase.MapGet("/levels/level10/enterprise", async () =>
        {
            await EnterpriseArchitectureDemo.RunEnterpriseTestHarnessAsync();
            return Results.Ok(new { Status = "Success", Description = "Enterprise 4-layer defense in depth and testing harness completed." });
        });
    }
}
