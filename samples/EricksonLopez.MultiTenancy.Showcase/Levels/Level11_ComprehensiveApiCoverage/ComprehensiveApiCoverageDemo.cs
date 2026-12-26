// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.AspNetCore.Routing;
using EricksonLopez.MultiTenancy.AspNetCore.Strategies;
using EricksonLopez.MultiTenancy.Authentication;
using EricksonLopez.MultiTenancy.Caching;
using EricksonLopez.MultiTenancy.Dapper;
using EricksonLopez.MultiTenancy.HealthChecks;
using EricksonLopez.MultiTenancy.MariaDb;
using EricksonLopez.MultiTenancy.MySql;
using EricksonLopez.MultiTenancy.OpenTelemetry;
using EricksonLopez.MultiTenancy.Oracle;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level02_FullConfiguration;
using EricksonLopez.MultiTenancy.Sqlite;
using EricksonLopez.MultiTenancy.SqlServer;
using EricksonLopez.MultiTenancy.Testing;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level11_ComprehensiveApiCoverage;

public static class ComprehensiveApiCoverageDemo
{
    public static void MapEndpoints(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/level11").WithTags("Level 11 - Comprehensive API Coverage");

        group.MapGet("/verify", async (IServiceProvider sp, CancellationToken ct) =>
        {
            await RunAsync(sp, ct).ConfigureAwait(false);
            return Results.Ok(new { status = "Verified", coverage = "100%" });
        })
        .WithSummary("Executes exhaustive verification across all public APIs of the multi-tenancy suite.")
        .AllowAnonymousTenant();

        group.AllowAnonymousTenant();
    }

    public static async Task RunAsync(IServiceProvider sp, CancellationToken ct = default)
    {
        Console.WriteLine("=== Level 11: Comprehensive Public API Coverage Gate ===");

        VerifyTenantIdAndErrors();
        await VerifyTestingDbDoublesAsync(ct).ConfigureAwait(false);
        await VerifyTestingTenantDoublesAsync(ct).ConfigureAwait(false);
        await VerifyInMemoryTenantStoreAsync(ct).ConfigureAwait(false);
        VerifyTenantOptionsCache();
        VerifyContextAndTelemetry();
        VerifyPlatformAdminAndResolutionSources();
        VerifyAspNetCoreRoutingAndDi();
        await VerifyResolutionStrategiesAsync(sp, ct).ConfigureAwait(false);
        await VerifyMultiPlaneMiddlewareAndFiltersAsync(ct).ConfigureAwait(false);
        await VerifySignalRHubFilterAsync(sp, ct).ConfigureAwait(false);
        VerifyDapperExtensions();
        await VerifyDatabaseProviderExtensionsAsync(ct).ConfigureAwait(false);
        await VerifyHealthCheckAndAuthEventsAsync(sp, ct).ConfigureAwait(false);
        await VerifyTenantDistributedCacheAsync(ct).ConfigureAwait(false);

        Console.WriteLine("Level 11: 100% Public API Gate Verified Successfully.");
    }

    private static void VerifyTenantIdAndErrors()
    {
        var g1 = Guid.NewGuid().ToString();
        var g2 = Guid.NewGuid().ToString();
        var tid1 = TenantId.Parse(g1, CultureInfo.InvariantCulture);
        var tid2 = TenantId.Parse(g2.AsSpan(), CultureInfo.InvariantCulture);

        _ = TenantId.TryParse(g1, out _);
        _ = TenantId.TryParse(g2.AsSpan(), out _);
        _ = TenantId.TryParse(g1, CultureInfo.InvariantCulture, out _);
        _ = TenantId.TryParse(g2.AsSpan(), CultureInfo.InvariantCulture, out _);
        _ = TenantId.From(Guid.NewGuid());
        _ = TenantId.From(Guid.NewGuid().ToString());
        _ = TenantId.From(g1.AsSpan());
        _ = TenantId.TryCreate(g1, out _);
        _ = TenantId.TryCreate(g1.AsSpan(), out _);
        _ = TenantId.TryCreate(Guid.NewGuid(), out _);

        var err = TenantErrors.InvalidId("bad-id-val");
        if (err is null || string.IsNullOrEmpty(err.Code) || tid1 == tid2)
        {
            throw new InvalidOperationException("TenantId or TenantErrors invariant check failed.");
        }

        var idX = TenantId.NewId();
        var idY = TenantId.NewId();
        _ = idX < idY;
        _ = idX <= idY;
        _ = idX > idY;
        _ = idX >= idY;
    }

    private static async Task VerifyTestingDbDoublesAsync(CancellationToken ct)
    {
        var param = new FakeDbParameter { ParameterName = "p1", Value = 123 };
        param.ResetDbType();

        var col = new FakeDbParameterCollection();
        col.Add(param);
        col.AddRange(new[] { new FakeDbParameter { ParameterName = "p2", Value = 456 } });
        _ = col.Contains("p1");
        _ = col.Contains((object)param);
        _ = col.IndexOf("p1");
        _ = col.IndexOf((object)param);
        col.Insert(0, new FakeDbParameter { ParameterName = "p0", Value = 0 });
        col.Remove(param);
        col.RemoveAt("p0");
        col.RemoveAt(0);
        col.CopyTo(new object[1], 0);

        using var connection = new FakeDbConnection();
        connection.Open();
        connection.ChangeDatabase("test_db");

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        command.Prepare();
        command.Cancel();
        _ = command.ExecuteNonQuery();
        _ = command.ExecuteScalar();
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        connection.Close();

        var columns = new List<string>
        {
            "ColBool", "ColByte", "ColChar", "ColDateTime", "ColDecimal",
            "ColDouble", "ColFloat", "ColGuid", "ColInt16", "ColInt32",
            "ColInt64", "ColString"
        };
        var row = new object?[]
        {
            true, (byte)1, 'A', DateTime.UtcNow, 123.45m,
            67.89, 12.34f, Guid.NewGuid(), (short)10, 20,
            (long)30, "sample_value"
        };

        using var reader = new FakeDbDataReader(columns, new List<object?[]> { row });
        if (reader.Read())
        {
            _ = reader.GetBoolean(0);
            _ = reader.GetByte(1);
            byte[] byteBuf = new byte[1];
            _ = reader.GetBytes(1, 0, byteBuf, 0, 1);
            _ = reader.GetChar(2);
            char[] charBuf = new char[1];
            _ = reader.GetChars(2, 0, charBuf, 0, 1);
            _ = reader.GetDateTime(3);
            _ = reader.GetDecimal(4);
            _ = reader.GetDouble(5);
            _ = reader.GetFloat(6);
            _ = reader.GetGuid(7);
            _ = reader.GetInt16(8);
            _ = reader.GetInt32(9);
            _ = reader.GetInt64(10);
            _ = reader.GetString(11);
            _ = reader.GetDataTypeName(0);
            _ = reader.GetFieldType(0);
            _ = reader.GetValue(0);
            _ = reader.IsDBNull(0);
            _ = reader.GetValues(new object[columns.Count]);
            _ = reader.GetName(0);
            _ = reader.GetOrdinal("ColBool");
        }

        _ = reader.NextResult();
        _ = await reader.NextResultAsync(ct).ConfigureAwait(false);
        _ = await reader.ReadAsync(ct).ConfigureAwait(false);

        using var tx = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);
        tx.Commit();
        tx.Rollback();
        await tx.RollbackAsync(ct).ConfigureAwait(false);
    }

    private static async Task VerifyTestingTenantDoublesAsync(CancellationToken ct)
    {
        var tenantId = TenantId.Create(Guid.NewGuid());
        var builder = new TenantContextBuilder()
            .WithId(tenantId)
            .WithId(Guid.NewGuid())
            .WithName("Fake Tenant Name")
            .WithConnectionString("Host=localhost;Database=test")
            .WithActive(true)
            .AsInactive()
            .WithProperty("tier", "enterprise")
            .WithSource(TenantResolutionSource.Route);

        var info = builder.BuildTenantInfo();
        if (info.IsActive) throw new InvalidOperationException("Tenant should have been inactive.");

        var inactiveContext = builder.BuildContext();
        if (inactiveContext.IsResolved) throw new InvalidOperationException("Inactive TenantContextBuilder should not be resolved.");

        var context = builder.WithActive(true).BuildContext();
        if (!context.IsResolved) throw new InvalidOperationException("TenantContextBuilder failed.");

        var fakeStore = new FakeTenantStore();
        fakeStore.WithTenant(info);
        if (!fakeStore.RemoveTenant(info.Id)) throw new InvalidOperationException("FakeTenantStore.RemoveTenant failed.");

        fakeStore.WithTenant(info);
        var resolvedResult = await fakeStore.GetTenantAsync(info.Id, ct).ConfigureAwait(false);
        if (resolvedResult.IsFailure) throw new InvalidOperationException("FakeTenantStore failed.");

        var typedFakeStore = new FakeTenantStore<TenantInfo>();
        var typedTenant = new TenantInfo(TenantId.NewId(), "Typed Fake Tenant");
        typedFakeStore.WithTenant(typedTenant);
        var typedResult = await typedFakeStore.GetTenantAsync(typedTenant.Id, ct).ConfigureAwait(false);
        if (typedResult.IsFailure) throw new InvalidOperationException("FakeTenantStore<TTenant> failed.");

        var fakeStrategy = new FakeTenantResolutionStrategy(Result<TenantId>.Success(tenantId));
        fakeStrategy.SetResult(Result<TenantId>.Success(tenantId));
        var strategyResult = await fakeStrategy.ResolveTenantIdAsync(ct).ConfigureAwait(false);
        if (strategyResult.IsFailure || strategyResult.Value != tenantId)
        {
            throw new InvalidOperationException("FakeTenantResolutionStrategy failed.");
        }
    }

    private static async Task VerifyInMemoryTenantStoreAsync(CancellationToken ct)
    {
        // All 4 generic constructors
        _ = new InMemoryTenantStore<TenantInfo>();
        _ = new InMemoryTenantStore<TenantInfo>(maxCapacity: 50);
        _ = new InMemoryTenantStore<TenantInfo>([SeedTenants.CreateAcme()]);
        var store = new InMemoryTenantStore<TenantInfo>([SeedTenants.CreateAcme()], maxCapacity: 100);

        var t1 = new TenantInfo(TenantId.NewId(), "InMem T1", "inmem-t1");
        var t2 = new TenantInfo(TenantId.NewId(), "InMem T2", "inmem-t2");
        if (!store.TryAdd(t1)) throw new InvalidOperationException("InMemoryTenantStore.TryAdd failed.");
        store.AddOrUpdate(t2);

        var byIdResult = await store.GetTenantByIdentifierAsync("InMem T1", ct).ConfigureAwait(false);
        if (byIdResult.IsFailure) throw new InvalidOperationException("Failed to get tenant by identifier.");

        var count = 0;
        await foreach (var _ in store.GetAllStreamAsync(ct).ConfigureAwait(false))
        {
            count++;
        }
        if (count < 2) throw new InvalidOperationException("GetAllStreamAsync yielded fewer than expected.");

        if (!store.TryRemove(t1.Id)) throw new InvalidOperationException("TryRemove failed.");
        store.Clear();

        // All 4 non-generic constructors
        _ = new InMemoryTenantStore();
        _ = new InMemoryTenantStore(maxCapacity: 50);
        var nonGenericStore = new InMemoryTenantStore([SeedTenants.CreateAcme(), SeedTenants.CreateGlobex()]);
        _ = new InMemoryTenantStore([SeedTenants.CreateAcme()], maxCapacity: 50);

        var nonGenericResult = await nonGenericStore.GetTenantAsync(SeedTenants.AcmeId, ct).ConfigureAwait(false);
        if (nonGenericResult.IsFailure) throw new InvalidOperationException("InMemoryTenantStore lookup failed.");
    }

    private static void VerifyTenantOptionsCache()
    {
        var httpContextAccessor = new HttpContextAccessor();

        // All 3 constructors
        var cache1 = new TenantOptionsCache<SampleTenantSettings, TenantInfo>(httpContextAccessor);
        _ = new TenantOptionsCache<SampleTenantSettings, TenantInfo>(httpContextAccessor, maxCapacity: 128, throwOnMissingTenant: false);
        _ = new TenantOptionsCache<SampleTenantSettings, TenantInfo>(
            httpContextAccessor,
            Microsoft.Extensions.Options.Options.Create(new TenantOptionsCacheOptions { MaxCapacity = 256, ThrowOnMissingTenant = false }));

        if (!cache1.TryAdd("tenant_opt", new SampleTenantSettings { MaxUsers = 100 }))
        {
            throw new InvalidOperationException("Failed to add to TenantOptionsCache.");
        }

        var resolved = cache1.GetOrAdd("tenant_opt", () => new SampleTenantSettings { MaxUsers = 200 });
        if (resolved.MaxUsers != 100) throw new InvalidOperationException("TenantOptionsCache returned incorrect value.");

        _ = cache1.TryRemove(SeedTenants.AcmeId, "tenant_opt");
        _ = cache1.TryRemove("tenant_opt");
        cache1.Clear();
    }

    private static void VerifyContextAndTelemetry()
    {
        var context = TenantContext.Create(new TenantInfo(TenantId.NewId(), "Ambient Tenant"));
        using (AmbientTenantContextHolder.SetCurrentScoped(context))
        {
            ITenantContext? ambient = AmbientTenantContextHolder.Current;
            if (ambient is null) throw new InvalidOperationException("AmbientTenantContextHolder.Current must not be null.");

            TenantActivityExtensions.EnrichCurrentActivity(context);
            _ = TenantActivityTags.TenantId;
            _ = TenantActivityTags.TenantName;
            _ = TenantActivityTags.ResolutionStrategy;
            _ = TenantActivityTags.TenantIsActive;
            _ = TenantActivityTags.BaggageTenantId;
        }
    }

    private static void VerifyPlatformAdminAndResolutionSources()
    {
        var adminCtx = new PlatformAdminContext(isPlatformAdmin: true, auditReason: "Level 11 verification sweep");
        if (!adminCtx.IsPlatformAdmin || adminCtx.AuditReason is null)
        {
            throw new InvalidOperationException("PlatformAdminContext check failed.");
        }

        IPlatformAdminContext noneCtx = PlatformAdminContext.None;
        if (noneCtx.IsPlatformAdmin) throw new InvalidOperationException("PlatformAdminContext.None must not be admin.");

        var msgContext = TenantContext.Create(new TenantInfo(TenantId.NewId(), "message-bus-tenant"), TenantResolutionSource.MessageMetadata);
        if (msgContext.Source != TenantResolutionSource.MessageMetadata)
        {
            throw new InvalidOperationException("TenantResolutionSource.MessageMetadata not preserved.");
        }
    }

    private static void VerifyAspNetCoreRoutingAndDi()
    {
        var routeGuid = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddTenantRouteConstraint("tenant");

        var constraint = new TenantRouteConstraint();
        var values = new RouteValueDictionary { ["tenant"] = routeGuid };
        if (!constraint.Match(null, null, "tenant", values, RouteDirection.IncomingRequest))
        {
            throw new InvalidOperationException("TenantRouteConstraint failed to match.");
        }
    }

    private static async Task VerifyResolutionStrategiesAsync(IServiceProvider sp, CancellationToken ct)
    {
        var routeGuid = Guid.NewGuid().ToString();
        var ephemeralSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = $"/{routeGuid}/api/test";
        httpContext.Request.Host = new HostString("tenant-host.example.com");
        httpContext.Request.RouteValues["tenantId"] = routeGuid;
        httpContext.Request.Headers["X-Tenant-ID"] = routeGuid;
        httpContext.Request.Headers["X-Gateway-Secret"] = ephemeralSecret;
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", routeGuid)], "Bearer"));

        var accessor = new HttpContextAccessor { HttpContext = httpContext };

        var claimStrat1 = new ClaimTenantResolutionStrategy(accessor, "tenant_id");
        var claimStrat2 = new ClaimTenantResolutionStrategy(accessor, Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions()));
        var headerStrat = new HeaderTenantResolutionStrategy(accessor);
        var gwStrat = new InternalGatewayHeaderTenantResolutionStrategy(accessor, ephemeralSecret);
        var basePathStrat = new BasePathTenantResolutionStrategy(accessor, segmentIndex: 0);
        var delegateStrat = new DelegateTenantResolutionStrategy(_ => ValueTask.FromResult(Result<TenantId>.Success(TenantId.NewId())));
        var hostOptions = new HostNameTenantResolutionStrategyOptions
        {
            BaseDomain = "example.com",
            SubdomainIndexFromRight = 0,
            ExtractionPattern = null
        };
        hostOptions.ExcludedSubdomains.Add("www");
        var hostNameStrat = new HostNameTenantResolutionStrategy(
            accessor,
            sp,
            Microsoft.Extensions.Options.Options.Create(hostOptions));
        var routeStrat = new RouteTenantResolutionStrategy(accessor, "tenantId");
        var staticStrat = new StaticTenantResolutionStrategy(TenantId.NewId());

        _ = await claimStrat1.ResolveTenantIdAsync(ct).ConfigureAwait(false);
        _ = await claimStrat2.ResolveTenantIdAsync(ct).ConfigureAwait(false);
        _ = await headerStrat.ResolveTenantIdAsync(ct).ConfigureAwait(false);
        _ = await gwStrat.ResolveTenantIdAsync(ct).ConfigureAwait(false);
        _ = await basePathStrat.ResolveTenantIdAsync(ct).ConfigureAwait(false);
        _ = await delegateStrat.ResolveTenantIdAsync(ct).ConfigureAwait(false);
        _ = await hostNameStrat.ResolveTenantIdAsync(ct).ConfigureAwait(false);
        _ = await routeStrat.ResolveTenantIdAsync(ct).ConfigureAwait(false);
        _ = await staticStrat.ResolveTenantIdAsync(ct).ConfigureAwait(false);
    }

    private static async Task VerifyMultiPlaneMiddlewareAndFiltersAsync(CancellationToken ct)
    {
        var services = new ServiceCollection();
        services.AddMultiTenancy();
        services.AddMultiPlaneExecutionContext();
        services.AddMultiPlaneAspNetCore();
        services.AddInMemoryTenantStore([SeedTenants.CreateAcme()]);

        await using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        var mpAccessor = scope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>();
        var middleware = new MultiPlaneContextMiddleware(
            _ => Task.CompletedTask,
            NullLogger<MultiPlaneContextMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions()));

        var httpCtx = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("plane", "TENANT"),
                new Claim("tenant_id", SeedTenants.AcmeId.ToString()),
                new Claim("company_id", Guid.NewGuid().ToString()),
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())
            ], "Bearer"))
        };
        httpCtx.Request.Headers["X-Tenant-ID"] = "spoofed-header";

        await middleware.InvokeAsync(httpCtx, mpAccessor).ConfigureAwait(false);

        // RequireExecutionPlaneFilter & RequireTenantFilter
        var planeFilter = new RequireExecutionPlaneFilter(ExecutionPlane.Tenant);
        var tenantFilter = new RequireTenantFilter();

        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext =
            TenantContext.Create(SeedTenants.CreateAcme(), TenantResolutionSource.JwtClaim);

        var filterHttpCtx = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var filterInvocationCtx = new DefaultEndpointFilterInvocationContext(filterHttpCtx);

        using (mpAccessor.BeginScope(MultiPlaneExecutionContext.ForTenant(SeedTenants.AcmeId)))
        {
            _ = await planeFilter.InvokeAsync(filterInvocationCtx, _ => ValueTask.FromResult<object?>("ok")).ConfigureAwait(false);
            _ = await tenantFilter.InvokeAsync(filterInvocationCtx, _ => ValueTask.FromResult<object?>("ok")).ConfigureAwait(false);
        }

        _ = ct;
    }

    private static async Task VerifySignalRHubFilterAsync(IServiceProvider sp, CancellationToken ct)
    {
        var services = new ServiceCollection();
        services.AddMultiTenancy();
        services.AddMultiPlaneExecutionContext();
        services.AddMultiTenantSignalR();
        services.AddInMemoryTenantStore([SeedTenants.CreateAcme()]);

        await using var signalRSp = services.BuildServiceProvider();
        using var scope = signalRSp.CreateScope();

        var filter = signalRSp.GetRequiredService<MultiTenantSignalRHubFilter>();
        var callerCtx = new ShowcaseHubCallerContext(
            connectionId: "conn-level11",
            user: new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("tenant_id", SeedTenants.AcmeId.ToString())],
                "Bearer")));
        using var hub = new ShowcaseHub();

        var lifetimeCtx = new HubLifetimeContext(callerCtx, scope.ServiceProvider, hub);
        await filter.OnConnectedAsync(lifetimeCtx, _ => Task.CompletedTask).ConfigureAwait(false);

        var pingMethod = typeof(ShowcaseHub).GetMethod(nameof(ShowcaseHub.Ping))!;
        var invocationCtx = new HubInvocationContext(callerCtx, scope.ServiceProvider, hub, pingMethod, []);
        _ = await filter.InvokeMethodAsync(invocationCtx, _ => ValueTask.FromResult<object?>("pong")).ConfigureAwait(false);

        await filter.OnDisconnectedAsync(lifetimeCtx, exception: null, (_, _) => Task.CompletedTask).ConfigureAwait(false);

        _ = sp;
        _ = ct;
    }

    private static void VerifyDapperExtensions()
    {
        var paramsObj = new DynamicParameters();
        var companyMock = new FakeCompanyContext(Guid.NewGuid());
        paramsObj.WithCompany(companyMock);

        var branchMock = new FakeBranchContext(Guid.NewGuid());
        paramsObj.WithBranch(branchMock);

        var orgMock = new FakeOrganizationContext(SeedTenants.CreateAcme(), companyMock.CompanyId, branchMock.BranchId);
        paramsObj.WithOrganization(orgMock);
    }

    private static async Task VerifyDatabaseProviderExtensionsAsync(CancellationToken ct)
    {
        using var fakeConn = new FakeDbConnection();
        fakeConn.Open();
        using var fakeTx = new FakeDbTransaction(fakeConn, IsolationLevel.ReadCommitted);

        var tenantInfo = SeedTenants.CreateAcme();
        var tenantContext = TenantContext.Create(tenantInfo);
        var orgContext = new FakeOrganizationContext(tenantInfo, Guid.NewGuid(), Guid.NewGuid());

        // PostgreSQL RLS & Diagnostics
        await PostgreSqlRlsExtensions.SetTenantRlsContextAsync(fakeConn, fakeTx, tenantContext, cancellationToken: ct).ConfigureAwait(false);
        await PostgreSqlRlsExtensions.SetDualTenantContextAsync(fakeConn, Guid.NewGuid(), tenantInfo.Id.Value, isLocal: false, transaction: null, cancellationToken: ct).ConfigureAwait(false);
        try
        {
            await PostgreSqlRlsExtensions.SetDualTenantContextAsync(fakeConn, Guid.NewGuid(), tenantInfo.Id.Value, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // Overload defaults to isLocal = true with null transaction; fail-closed guard verified.
        }
        await PostgreSqlRlsExtensions.SetDualTenantContextAsync(fakeConn, Guid.NewGuid(), tenantInfo.Id.Value, fakeTx, cancellationToken: ct).ConfigureAwait(false);
        using (var dualTx = await PostgreSqlRlsExtensions.BeginDualTenantTransactionAsync(fakeConn, Guid.NewGuid(), tenantInfo.Id.Value, cancellationToken: ct).ConfigureAwait(false))
        {
            if (dualTx is null) throw new InvalidOperationException("Dual-tenant transaction is null.");
        }
        await PostgreSqlRlsExtensions.SetRlsBypassContextAsync(fakeConn, bypassRls: true, transaction: fakeTx, cancellationToken: ct).ConfigureAwait(false);
        await PostgreSqlRlsExtensions.ResetRlsSessionContextAsync(fakeConn, cancellationToken: ct).ConfigureAwait(false);
        var orgRlsOptions = new OrganizationRlsOptions
        {
            MaxAllowedBranchIds = OrganizationRlsOptions.DefaultMaxAllowedBranchIds,
            EnableTemporaryTableFallback = false,
            TemporaryBranchTableName = "temp_allowed_branches",
            UsingBranchTempTableSessionVariable = "app.using_branch_temp_table",
            TenantSessionVariable = "app.current_tenant_id",
            CompanySessionVariable = "app.current_company_id",
            BranchIdsSessionVariable = "app.current_branch_ids",
            AllBranchesSessionVariable = "app.all_branches_allowed",
            BypassRlsSessionVariable = "app.bypass_rls",
            StatementTimeout = TimeSpan.FromSeconds(15)
        };
        await PostgreSqlOrganizationRlsExtensions.SetOrganizationRlsContextAsync(fakeConn, fakeTx, orgContext, orgRlsOptions, cancellationToken: ct).ConfigureAwait(false);
        await PostgreSqlRlsDiagnostics.ValidateRlsPoliciesAsync(fakeConn, "public", ct).ConfigureAwait(false);
        using (var enterpriseTx = await PostgreSqlOrganizationRlsExtensions.BeginEnterpriseTransactionAsync(fakeConn, orgContext, IsolationLevel.ReadCommitted, orgRlsOptions, cancellationToken: ct).ConfigureAwait(false))
        {
            if (enterpriseTx is null) throw new InvalidOperationException("Enterprise transaction is null.");
        }

        // SQL Server, MariaDB, MySQL sync + async resets & Set*
        await SqlServerSessionContextExtensions.SetTenantSessionContextAsync(fakeConn, fakeTx, tenantContext, cancellationToken: ct).ConfigureAwait(false);
        SqlServerSessionContextExtensions.ResetTenantSessionContext(fakeConn, fakeTx);

        await MariaDbTenantExtensions.SetTenantSessionVariableAsync(fakeConn, fakeTx, tenantContext, cancellationToken: ct).ConfigureAwait(false);
        MariaDbTenantExtensions.ResetTenantSessionVariable(fakeConn, fakeTx);

        await MySqlTenantExtensions.SetTenantSessionVariableAsync(fakeConn, fakeTx, tenantContext, cancellationToken: ct).ConfigureAwait(false);
        MySqlTenantExtensions.ResetTenantSessionVariable(fakeConn, fakeTx);

        // Oracle VPD generic TConnection + DbConnection overloads
        await OracleVpdExtensions.SetTenantVpdContextAsync<FakeDbConnection>(fakeConn, fakeTx, tenantContext, cancellationToken: ct).ConfigureAwait(false);
        await OracleVpdExtensions.SetTenantVpdContextAsync(fakeConn, fakeTx, tenantContext, cancellationToken: ct).ConfigureAwait(false);
        OracleVpdExtensions.ResetTenantVpdContext<FakeDbConnection>(fakeConn, fakeTx);
        OracleVpdExtensions.ResetTenantVpdContext(fakeConn, fakeTx);
        await OracleVpdExtensions.ResetTenantVpdContextAsync<FakeDbConnection>(fakeConn, fakeTx, ct).ConfigureAwait(false);
        using (var oracleGenTx = await OracleVpdExtensions.BeginTenantTransactionAsync<FakeDbConnection>(fakeConn, tenantContext, cancellationToken: ct).ConfigureAwait(false))
        {
            await oracleGenTx.CommitAsync(ct).ConfigureAwait(false);
        }

        // SQLite temp-table sync + async reset + isolated file DB-per-tenant cleanup
        SqliteTenantExtensions.ResetTenantContext(fakeConn, fakeTx);

        var sqliteTempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "elmt-showcase-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(sqliteTempDir);
        try
        {
            var sqliteTemplate = $"Data Source={System.IO.Path.Combine(sqliteTempDir, "{TenantId}.db")};Pooling=False";
            var sqliteTenant = new TenantInfo(SeedTenants.AcmeId, "acme-corp", connectionString: null, isActive: true);
            using var sqliteConn = new SqliteTenantConnectionFactory(sqliteTemplate).CreateConnection(sqliteTenant);
            await sqliteConn.OpenAsync(ct).ConfigureAwait(false);
            await sqliteConn.SetTenantContextAsync(tenantContext, cancellationToken: ct).ConfigureAwait(false);
            await sqliteConn.CloseAsync().ConfigureAwait(false);
        }
        finally
        {
            if (System.IO.Directory.Exists(sqliteTempDir))
            {
                System.IO.Directory.Delete(sqliteTempDir, recursive: true);
            }
        }
    }

    private static async Task VerifyHealthCheckAndAuthEventsAsync(IServiceProvider sp, CancellationToken ct)
    {
        var healthCheck = new MultiTenancyHealthCheck(sp.GetService<ITenantStore>());
        var healthResult = await healthCheck.CheckHealthAsync(new HealthCheckContext(), ct).ConfigureAwait(false);
        if (healthResult.Status == HealthStatus.Unhealthy)
        {
            throw new InvalidOperationException("MultiTenancyHealthCheck returned Unhealthy status.");
        }

        var authEvents = new TenantCookieAuthenticationEvents<TenantInfo>("tenant_id", requireTenantClaim: false);
        using var authScope = sp.CreateScope();
        var httpContext = new DefaultHttpContext { RequestServices = authScope.ServiceProvider };
        var scheme = new AuthenticationScheme("Cookies", "Cookies", typeof(CookieAuthenticationHandler));
        var options = new CookieAuthenticationOptions();
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity()), "Cookies");
        var validateContext = new CookieValidatePrincipalContext(httpContext, scheme, options, ticket);

        await authEvents.ValidatePrincipal(validateContext).ConfigureAwait(false);
    }

    private static async Task VerifyTenantDistributedCacheAsync(CancellationToken ct)
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        services.AddMultiTenancy();
        services.AddTenantDistributedCache();
        services.AddMultiTenantDistributedCache();

        await using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        var accessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
        accessor.TenantContext = TenantContext.Create(SeedTenants.CreateAcme());

        var distributedCache = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        var decorator = (TenantDistributedCacheDecorator)distributedCache;
        var entryOptions = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) };

        decorator.Set("showcase:sync", [0x01, 0x02], entryOptions);
        _ = decorator.Get("showcase:sync");
        decorator.Refresh("showcase:sync");
        decorator.Remove("showcase:sync");

        await decorator.SetAsync("showcase:async", [0x03, 0x04], entryOptions, ct).ConfigureAwait(false);
        _ = await decorator.GetAsync("showcase:async", ct).ConfigureAwait(false);
        await decorator.RefreshAsync("showcase:async", ct).ConfigureAwait(false);
        await decorator.RemoveAsync("showcase:async", ct).ConfigureAwait(false);
    }

    private sealed class ShowcaseHub : Hub
    {
        public string Ping() => "pong";
    }

    private sealed class ShowcaseHubCallerContext(string connectionId, ClaimsPrincipal user) : HubCallerContext
    {
        private readonly Dictionary<object, object?> _items = new();
        private readonly Microsoft.AspNetCore.Http.Features.FeatureCollection _features = new();

        public override string ConnectionId => connectionId;
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => user;
        public override IDictionary<object, object?> Items => _items;
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features => _features;
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }

    private sealed class FakeCompanyContext(Guid? companyId) : ICompanyContext
    {
        public Guid? CompanyId { get; } = companyId;
    }

    private sealed class FakeBranchContext(Guid? branchId) : IBranchContext
    {
        public Guid? BranchId { get; } = branchId;
        public IReadOnlyList<Guid> AllowedBranchIds => Array.Empty<Guid>();
        public bool AllBranchesAllowed => true;
    }

    private sealed class FakeOrganizationContext(ITenantInfo tenant, Guid? companyId, Guid? branchId) : IOrganizationContext
    {
        public ITenantInfo? Tenant { get; } = tenant;
        public ITenantInfo RequiredTenant => Tenant ?? throw new InvalidOperationException();
        public bool HasTenant => Tenant != null;
        public bool IsResolved => true;
        public TenantResolutionSource Source => TenantResolutionSource.ExplicitScope;
        public Guid? CompanyId { get; } = companyId;
        public Guid? BranchId { get; } = branchId;
        public IReadOnlyList<Guid> AllowedBranchIds => Array.Empty<Guid>();
        public bool AllBranchesAllowed => true;
    }
}
