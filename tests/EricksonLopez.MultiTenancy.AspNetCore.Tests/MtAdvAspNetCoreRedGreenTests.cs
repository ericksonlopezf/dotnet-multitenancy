// Copyright © Erickson Lopez. MIT License.
#nullable enable
#pragma warning disable CA2012 // ValueTask instances should be awaited (Safe to ignore in NSubstitute configurations)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.AspNetCore.Routing;
using EricksonLopez.MultiTenancy.AspNetCore.Strategies;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MtAdvAspNetCoreRedGreenTests
{
    private static readonly Guid TenantAGuid = Guid.Parse("11111111-1111-7000-8000-000000000001");
    private static readonly TenantId TenantAId = new(TenantAGuid);
    private static readonly Guid TenantBGuid = Guid.Parse("22222222-2222-7000-8000-000000000002");
    private static readonly TenantId TenantBId = new(TenantBGuid);
    private static readonly Guid CompanyAGuid = Guid.Parse("33333333-3333-7000-8000-000000000003");
    private static readonly Guid BranchAGuid = Guid.Parse("44444444-4444-7000-8000-000000000004");
    private static readonly Guid BranchBGuid = Guid.Parse("55555555-5555-7000-8000-000000000005");
    private static readonly Guid UserAGuid = Guid.Parse("66666666-6666-7000-8000-000000000006");
    private static readonly Guid ServicePrincipalGuid = Guid.Parse("77777777-7777-7000-8000-000000000007");

    [Fact]
    public async Task MT_ADV_004_MultiPlaneMiddleware_UnconditionallyBlocksBootstrapAndContaminatedControlOverHttp()
    {
        var observedPlane = ExecutionPlane.Unspecified;
        var nextCalled = false;
        var accessor = new AmbientMultiPlaneContextAccessor();

        // Even when RejectInvalidPlaneOnAuthenticatedRequests = false AND [AllowAnonymousTenant] is attached,
        // ExecutionPlane.Bootstrap MUST NEVER enter BeginScope over HTTP.
        var relaxedMw = new MultiPlaneContextMiddleware(
            _ =>
            {
                nextCalled = true;
                observedPlane = accessor.Current.Plane;
                return Task.CompletedTask;
            },
            NullLogger<MultiPlaneContextMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions
            {
                RejectInvalidPlaneOnAuthenticatedRequests = false
            }));

        var bootstrapCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("plane", "BOOTSTRAP") }, "TestAuth"))
        };
        bootstrapCtx.Response.Body = new MemoryStream();
        bootstrapCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()),
            "public"));

        await relaxedMw.InvokeAsync(bootstrapCtx, accessor);

        nextCalled.Should().BeFalse();
        observedPlane.Should().NotBe(ExecutionPlane.Bootstrap, "ExecutionPlane.Bootstrap is strictly prohibited over HTTP transports");
        bootstrapCtx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // Non-GUID tenant_id / company_id / sp_id claim on ExecutionPlane.Control is rejected as contamination (403)
        var strictMw = new MultiPlaneContextMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            NullLogger<MultiPlaneContextMiddleware>.Instance);

        foreach (var (claimType, claimValue) in new[]
                 {
                     ("tenant_id", "acme-slug"),
                     ("company_id", "holding-alpha"),
                     ("sp_id", "svc-worker-01")
                 })
        {
            var contaminatedControl = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[]
                    {
                        new Claim("plane", "CONTROL"),
                        new Claim(claimType, claimValue)
                    },
                    "Bearer"))
            };
            contaminatedControl.Response.Body = new MemoryStream();
            contaminatedControl.SetEndpoint(new Endpoint(
                _ => Task.CompletedTask,
                new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()),
                "control-with-anon-tenant"));

            await strictMw.InvokeAsync(contaminatedControl, accessor);
            nextCalled.Should().BeFalse();
            contaminatedControl.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        }

        // Default UntrustedHeadersToStrip includes X-Execution-Plane and rejects multiple X-Branch-Id headers with 400
        var headerCheckCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[]
                {
                    new Claim("plane", "TENANT"),
                    new Claim("tenant_id", TenantAGuid.ToString("D"))
                },
                "Bearer"))
        };
        headerCheckCtx.Request.Headers["X-Execution-Plane"] = "CONTROL";
        var strippedObserved = true;
        var stripMw = new MultiPlaneContextMiddleware(
            ctx =>
            {
                strippedObserved = !ctx.Request.Headers.ContainsKey("X-Execution-Plane");
                return Task.CompletedTask;
            },
            NullLogger<MultiPlaneContextMiddleware>.Instance);

        await stripMw.InvokeAsync(headerCheckCtx, accessor);
        strippedObserved.Should().BeTrue();

        var multiBranchCtx = new DefaultHttpContext
        {
            User = headerCheckCtx.User
        };
        multiBranchCtx.Response.Body = new MemoryStream();
        multiBranchCtx.Request.Headers["X-Branch-Id"] = new StringValues(new[] { BranchAGuid.ToString("D"), BranchBGuid.ToString("D") });

        await strictMw.InvokeAsync(multiBranchCtx, accessor);
        multiBranchCtx.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
    }

    [Fact]
    public async Task MT_ADV_004_MultiPlaneMiddleware_ValidateTenantActiveInStore_RejectsInactiveAndMissingTenants()
    {
        var store = new InMemoryTenantStore();
        store.AddOrUpdate(new TenantInfo(TenantAId, "acme", isActive: false));

        using var sp = new ServiceCollection()
            .AddSingleton<ITenantStore>(store)
            .BuildServiceProvider();

        var nextCalled = false;
        var mw = new MultiPlaneContextMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            NullLogger<MultiPlaneContextMiddleware>.Instance);

        // Inactive tenant -> 403 Forbidden
        var inactiveCtx = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim("plane", "TENANT"), new Claim("tenant_id", TenantAGuid.ToString("D")) },
                "Bearer"))
        };
        inactiveCtx.Response.Body = new MemoryStream();
        await mw.InvokeAsync(inactiveCtx, new AmbientMultiPlaneContextAccessor());
        nextCalled.Should().BeFalse();
        inactiveCtx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // Missing tenant -> 403 Forbidden
        var missingCtx = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim("plane", "TENANT"), new Claim("tenant_id", TenantBGuid.ToString("D")) },
                "Bearer"))
        };
        missingCtx.Response.Body = new MemoryStream();
        await mw.InvokeAsync(missingCtx, new AmbientMultiPlaneContextAccessor());
        nextCalled.Should().BeFalse();
        missingCtx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // Infrastructure outage (ErrorType.Failure) -> 503 Service Unavailable
        var failingStore = Substitute.For<ITenantStore>();
        failingStore.GetTenantAsync(TenantAId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Failure(Error.Failure("Store.Timeout", "Upstream store timed out."))));
        using var failingSp = new ServiceCollection()
            .AddSingleton(failingStore)
            .BuildServiceProvider();

        var outageCtx = new DefaultHttpContext
        {
            RequestServices = failingSp,
            User = inactiveCtx.User
        };
        outageCtx.Response.Body = new MemoryStream();
        await mw.InvokeAsync(outageCtx, new AmbientMultiPlaneContextAccessor());
        nextCalled.Should().BeFalse();
        outageCtx.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
    }

    [Fact]
    public void MT_ADV_011_StrategyRegistrations_AreIdempotentAndRejectEmptyStaticTenantId()
    {
        var services = new ServiceCollection();
        services.AddAspNetCoreMultiTenancy();
        services.AddRouteTenantStrategy();
        services.AddRouteTenantStrategy();
        services.AddHostNameTenantStrategy();
        services.AddHostNameTenantStrategy(o => o.BaseDomain = "saas.io");
        services.AddBasePathStrategy(0);
        services.AddBasePathStrategy(1);

        Action registerEmptyStatic = () => services.AddStaticTenantStrategy(TenantId.Empty);
        registerEmptyStatic.Should().Throw<ArgumentException>().WithParameterName("tenantId");

        using var sp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var strategies = sp.GetServices<ITenantResolutionStrategy>().ToList();
        strategies.Count(s => s is ClaimTenantResolutionStrategy).Should().Be(1);
        strategies.Count(s => s is RouteTenantResolutionStrategy).Should().Be(1);
        strategies.Count(s => s is HostNameTenantResolutionStrategy).Should().Be(1);
        strategies.Count(s => s is BasePathTenantResolutionStrategy).Should().Be(1);
    }

    [Fact]
    public async Task MT_ADV_012_TenantResolutionMiddleware_InactiveTenant_StoreFailure503_JsonInjection_AndHasStarted()
    {
        var nextCalled = false;
        var mw = new TenantResolutionMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            NullLogger<TenantResolutionMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
            {
                FailOnStoreMiss = false // Even when FailOnStoreMiss is false, ErrorType.Failure & Inactive must fail closed!
            }));

        var strategy = new StaticTenantResolutionStrategy(TenantAId);

        // 1. Inactive tenant in store -> 403 Forbidden ProblemDetails
        var store = new InMemoryTenantStore();
        store.AddOrUpdate(new TenantInfo(TenantAId, "acme", isActive: false));

        var inactiveCtx = new DefaultHttpContext();
        inactiveCtx.Response.Body = new MemoryStream();
        var accessor1 = new ScopedTenantContextAccessor();
        await mw.InvokeAsync(inactiveCtx, new[] { strategy }, store, accessor1);

        nextCalled.Should().BeFalse();
        accessor1.TenantContext.Should().BeNull();
        inactiveCtx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        inactiveCtx.Response.ContentType.Should().Be("application/problem+json");
        var inactiveJson = ReadJsonBody(inactiveCtx);
        inactiveJson.RootElement.GetProperty("code").GetString().Should().Be("Tenant.Inactive");

        // 2. Inactive tenant on [AllowAnonymousTenant] endpoint passes through without binding inactive tenant
        var anonCtx = new DefaultHttpContext();
        anonCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()),
            "health"));
        var accessorAnon = new ScopedTenantContextAccessor();
        await mw.InvokeAsync(anonCtx, new[] { strategy }, store, accessorAnon);
        nextCalled.Should().BeTrue();
        accessorAnon.TenantContext.Should().BeNull();

        // 3. Store infrastructure failure (ErrorType.Failure) -> 503 Service Unavailable
        nextCalled = false;
        var failingStore = Substitute.For<ITenantStore>();
        failingStore.GetTenantAsync(TenantAId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Failure(Error.Failure("TenantStore.Unavailable", "Database connection pool exhausted."))));

        var failureCtx = new DefaultHttpContext();
        failureCtx.Response.Body = new MemoryStream();
        await mw.InvokeAsync(failureCtx, new[] { strategy }, failingStore, new ScopedTenantContextAccessor());

        nextCalled.Should().BeFalse();
        failureCtx.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        var failureJson = ReadJsonBody(failureCtx);
        failureJson.RootElement.GetProperty("code").GetString().Should().Be("TenantStore.Unavailable");

        // 4. JSON Injection attempt in userTenantClaim -> escaped cleanly by Utf8JsonWriter
        var maliciousClaim = "evil\"}\n,\"injected\":true,\"tail\":\"";
        var injectionCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("tenant_id", maliciousClaim) }, "Bearer"))
        };
        injectionCtx.Response.Body = new MemoryStream();
        store.AddOrUpdate(new TenantInfo(TenantAId, "acme", isActive: true));

        await mw.InvokeAsync(injectionCtx, new[] { strategy }, store, new ScopedTenantContextAccessor());
        injectionCtx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        using var parsedDoc = ReadJsonBody(injectionCtx);
        parsedDoc.RootElement.TryGetProperty("injected", out _).Should().BeFalse("JSON injection must never escape detail string");
        parsedDoc.RootElement.GetProperty("detail").GetString().Should().Contain(maliciousClaim);

        // 5. Response.HasStarted == true -> fails closed without mutating headers/status or calling _next
        nextCalled = false;
        var startedFeature = Substitute.For<IHttpResponseFeature>();
        startedFeature.HasStarted.Returns(true);
        startedFeature.Headers.Returns(new HeaderDictionary());
        var features = new FeatureCollection();
        features.Set(startedFeature);
        features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(new MemoryStream()));
        features.Set<IHttpRequestFeature>(new HttpRequestFeature());
        var startedCtx = new DefaultHttpContext(features)
        {
            User = injectionCtx.User
        };

        await mw.InvokeAsync(startedCtx, new[] { strategy }, store, new ScopedTenantContextAccessor());
        nextCalled.Should().BeFalse();
    }

    [Fact]
    public async Task MT_ADV_013_HoldingCompanyClaims_FormatNGuids_SlugMatching_AndVerifiedGatewayPassThrough()
    {
        var store = new InMemoryTenantStore();
        store.AddOrUpdate(new TenantInfo(TenantAId, "acme", isActive: true));

        var httpAccessor = new HttpContextAccessor();
        using var sp = new ServiceCollection()
            .AddSingleton<IHttpContextAccessor>(httpAccessor)
            .AddSingleton<ITenantStore>(store)
            .AddSingleton<ITenantLookupStore>(store)
            .BuildServiceProvider();

        var mw = new TenantResolutionMiddleware(
            _ => Task.CompletedTask,
            NullLogger<TenantResolutionMiddleware>.Instance);

        // 1. 1:N Holding JWT with company_id != tid AND "N"-format GUID in tid -> succeeds without false 403!
        var holdingCtx = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[]
                {
                    new Claim("company_id", CompanyAGuid.ToString("D")),
                    new Claim("org_id", CompanyAGuid.ToString("D")),
                    new Claim("tid", TenantAGuid.ToString("N"))
                },
                "Bearer"))
        };
        holdingCtx.Request.Host = new HostString("acme.saas.io");
        httpAccessor.HttpContext = holdingCtx;

        var claimStrategy = new ClaimTenantResolutionStrategy(httpAccessor);
        var hostStrategy = new HostNameTenantResolutionStrategy(httpAccessor, sp);
        var accessor1 = new ScopedTenantContextAccessor();

        await mw.InvokeAsync(holdingCtx, new ITenantResolutionStrategy[] { claimStrategy, hostStrategy }, store, accessor1);
        holdingCtx.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        accessor1.TenantContext.Should().NotBeNull();
        accessor1.TenantContext!.RequiredTenant.Id.Should().Be(TenantAId);

        // 2. Slug claim ("tenant": "acme") + HostName resolution ("acme.saas.io") -> 200 OK
        var slugMatchCtx = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("tenant", "ACME") }, "Bearer"))
        };
        slugMatchCtx.Request.Host = new HostString("acme.saas.io");
        httpAccessor.HttpContext = slugMatchCtx;
        var accessor2 = new ScopedTenantContextAccessor();

        await mw.InvokeAsync(slugMatchCtx, new ITenantResolutionStrategy[] { claimStrategy, hostStrategy }, store, accessor2);
        slugMatchCtx.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        accessor2.TenantContext!.RequiredTenant.Id.Should().Be(TenantAId);

        // 3. Mismatched slug claim ("tenant": "globex") on "acme.saas.io" -> 403 Forbidden
        var slugMismatchCtx = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("tenant", "globex") }, "Bearer"))
        };
        slugMismatchCtx.Response.Body = new MemoryStream();
        slugMismatchCtx.Request.Host = new HostString("acme.saas.io");
        httpAccessor.HttpContext = slugMismatchCtx;

        await mw.InvokeAsync(slugMismatchCtx, new ITenantResolutionStrategy[] { claimStrategy, hostStrategy }, store, new ScopedTenantContextAccessor());
        slugMismatchCtx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // 4. Authenticated user without tenant claim resolved via verified InternalGatewayHeaderTenantResolutionStrategy -> 200 OK
        var gatewayCtx = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "alice@corp.io") }, "Oidc"))
        };
        gatewayCtx.Request.Headers["X-Gateway-Secret"] = "gw-shared-secret-2026-strong";
        gatewayCtx.Request.Headers["X-Tenant-ID"] = TenantAGuid.ToString("D");
        httpAccessor.HttpContext = gatewayCtx;

        var gatewayStrategy = new InternalGatewayHeaderTenantResolutionStrategy(httpAccessor, "gw-shared-secret-2026-strong");
        var accessorGw = new ScopedTenantContextAccessor();

        await mw.InvokeAsync(gatewayCtx, new ITenantResolutionStrategy[] { claimStrategy, gatewayStrategy }, store, accessorGw);
        gatewayCtx.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        accessorGw.TenantContext!.RequiredTenant.Id.Should().Be(TenantAId);
    }

    [Fact]
    public async Task MT_ADV_014_UnauthenticatedSecondaryIdentityBleed_AndConfiguredCustomTenantClaimType()
    {
        // 1. Primary authenticated identity has NO tenant claim; secondary UNAUTHENTICATED identity has tenant_id -> must NOT resolve!
        var primaryAuth = new ClaimsIdentity(new[] { new Claim("sub", UserAGuid.ToString("D")) }, "Bearer");
        var secondaryUnauth = new ClaimsIdentity(new[] { new Claim("tenant_id", TenantAGuid.ToString("D")) }); // IsAuthenticated == false
        var multiIdentityPrincipal = new ClaimsPrincipal(new[] { primaryAuth, secondaryUnauth });

        var httpAccessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext { User = multiIdentityPrincipal }
        };

        var strategy = new ClaimTenantResolutionStrategy(httpAccessor);
        var res = await strategy.ResolveTenantIdAsync();
        res.IsFailure.Should().BeTrue("claims on unauthenticated secondary ClaimsIdentity must never resolve a tenant");

        // 2. AddAspNetCoreMultiTenancy(o => o.TenantClaimType = "custom_org_tenant") wires into DI-resolved ClaimTenantResolutionStrategy
        var services = new ServiceCollection();
        services.AddAspNetCoreMultiTenancy(o => o.TenantClaimType = "custom_org_tenant");

        using var sp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var diHttpAccessor = sp.GetRequiredService<IHttpContextAccessor>();
        diHttpAccessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim("custom_org_tenant", TenantAGuid.ToString("D")) },
                "Bearer"))
        };

        var diStrategy = sp.GetServices<ITenantResolutionStrategy>().Single();
        var diResult = await diStrategy.ResolveTenantIdAsync();
        diResult.IsSuccess.Should().BeTrue();
        diResult.Value.Should().Be(TenantAId);
    }

    [Fact]
    public async Task MT_ADV_015_016_017_ConflictingClaims_MultiHeaderSmuggling_AndGatewaySecretHardening()
    {
        var tA = TenantId.NewId();
        var tB = TenantId.NewId();

        var httpAccessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[]
                    {
                        new Claim("tenant_id", tA.ToString()),
                        new Claim("tenant_id", tB.ToString())
                    },
                    "Bearer"))
            }
        };

        var claimStrategy = new ClaimTenantResolutionStrategy(httpAccessor);
        var claimRes = await claimStrategy.ResolveTenantIdAsync();
        claimRes.IsFailure.Should().BeTrue("contradictory tenant claims in a single JWT must fail closed");
        claimRes.Error.Code.Should().Be("Tenant.InvalidId");

        // Middleware also blocks conflicting principal claims even if another strategy (e.g. Host/Static) succeeds
        var mw = new TenantResolutionMiddleware(_ => Task.CompletedTask, NullLogger<TenantResolutionMiddleware>.Instance);
        httpAccessor.HttpContext.Response.Body = new MemoryStream();
        await mw.InvokeAsync(
            httpAccessor.HttpContext,
            new ITenantResolutionStrategy[] { new StaticTenantResolutionStrategy(tB) },
            new InMemoryTenantStore(new[] { new TenantInfo(tB, "b") }),
            new ScopedTenantContextAccessor());
        httpAccessor.HttpContext.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // Duplicate X-Tenant-ID headers (including empty element smuggling ["", tB])
        var headerHttpAccessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        headerHttpAccessor.HttpContext.Request.Headers["X-Tenant-ID"] = new StringValues(new[] { "", tB.ToString() });
        var headerStrategy = new HeaderTenantResolutionStrategy(headerHttpAccessor);
        var headerRes = await headerStrategy.ResolveTenantIdAsync();
        headerRes.IsFailure.Should().BeTrue("duplicate X-Tenant-ID headers must be rejected without concatenation");

        // InternalGatewayHeader: duplicate secret headers, duplicate tenant headers, and oversized > 4096 secret
        var gwHttpAccessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        var gwStrategy = new InternalGatewayHeaderTenantResolutionStrategy(gwHttpAccessor, "trusted-gateway-secret");

        gwHttpAccessor.HttpContext.Request.Headers["X-Gateway-Secret"] = new StringValues(new[] { "", "trusted-gateway-secret" });
        gwHttpAccessor.HttpContext.Request.Headers["X-Tenant-ID"] = tA.ToString();
        (await gwStrategy.ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        gwHttpAccessor.HttpContext.Request.Headers["X-Gateway-Secret"] = "trusted-gateway-secret";
        gwHttpAccessor.HttpContext.Request.Headers["X-Tenant-ID"] = new StringValues(new[] { tA.ToString(), tB.ToString() });
        (await gwStrategy.ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        var oversizedSecret = new string('S', 4097);
        var oversizedGwStrategy = new InternalGatewayHeaderTenantResolutionStrategy(gwHttpAccessor, oversizedSecret);
        gwHttpAccessor.HttpContext.Request.Headers["X-Gateway-Secret"] = oversizedSecret;
        gwHttpAccessor.HttpContext.Request.Headers["X-Tenant-ID"] = tA.ToString();
        (await oversizedGwStrategy.ResolveTenantIdAsync()).IsFailure.Should().BeTrue("secrets exceeding 4096 chars must be capped against DoS");
    }

    [Fact]
    public async Task MT_ADV_018_HostNameStrategy_ExcludedSubdomains_CaseInsensitiveRegex_ConsecutiveDots_AndRequestServices()
    {
        var store = new InMemoryTenantStore();
        store.AddOrUpdate(new TenantInfo(TenantAId, "acme"));
        store.AddOrUpdate(new TenantInfo(TenantBId, "www")); // Even if "www" exists in store, ExcludedSubdomains blocks it!

        var rootSp = new ServiceCollection().BuildServiceProvider();
        using var requestSp = new ServiceCollection()
            .AddSingleton<ITenantLookupStore>(store)
            .BuildServiceProvider();

        var options = Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions
        {
            ExtractionPattern = @"^service-(?<tenant>[a-z0-9]+)-eu\.cloud\.io$"
        });
        options.Value.ExcludedSubdomains.Add("www");
        options.Value.ExcludedSubdomains.Add("api");

        var httpAccessor = new HttpContextAccessor();
        var strategy = new HostNameTenantResolutionStrategy(httpAccessor, rootSp, options);

        // 1. Excluded subdomain "WWW.saas.io" -> skipped without resolving "www"
        httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = requestSp };
        httpAccessor.HttpContext.Request.Host = new HostString("WWW.saas.io");
        (await strategy.ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        // 2. Uppercase host with lowercase ExtractionPattern -> resolves "acme" via RegexOptions.IgnoreCase
        httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = requestSp };
        httpAccessor.HttpContext.Request.Host = new HostString("SERVICE-ACME-EU.CLOUD.IO.");
        var regexRes = await strategy.ResolveTenantIdAsync();
        regexRes.IsSuccess.Should().BeTrue();
        regexRes.Value.Should().Be(TenantAId);

        // 3. Consecutive dots & bracketed IPv6 -> rejected immediately
        httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = requestSp };
        httpAccessor.HttpContext.Request.Host = new HostString("acme..saas.io");
        (await strategy.ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        httpAccessor.HttpContext.Request.Host = new HostString("[::1]:5000");
        (await strategy.ResolveTenantIdAsync()).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task MT_ADV_019_BasePathTraversal_SingleStoreLookupStash_AndZeroAllocRouteFastPaths()
    {
        var lookupStore = Substitute.For<ITenantStore, ITenantLookupStore>();
        var tenantInfo = new TenantInfo(TenantAId, "acme");
        ((ITenantLookupStore)lookupStore).GetTenantByIdentifierAsync("acme", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Success(tenantInfo)));

        using var sp = new ServiceCollection()
            .AddSingleton(lookupStore)
            .BuildServiceProvider();

        var httpAccessor = new HttpContextAccessor();
        var basePathStrategy = new BasePathTenantResolutionStrategy(httpAccessor, sp, segmentIndex: 0);

        // 1. Dot-segment path traversal anywhere in path MUST fail closed
        foreach (var traversalPath in new[] { "/acme/../admin", "/./acme/orders", "/acme/orders/..", "/.." })
        {
            httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = sp };
            httpAccessor.HttpContext.Request.Path = new PathString(traversalPath);
            (await basePathStrategy.ResolveTenantIdAsync()).IsFailure.Should().BeTrue($"path '{traversalPath}' must be rejected");
        }

        // 2. Valid base path stashes resolved tenant so TenantResolutionMiddleware does NOT double-query ITenantStore
        httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = sp };
        httpAccessor.HttpContext.Request.Path = new PathString("/acme/orders");
        var mw = new TenantResolutionMiddleware(_ => Task.CompletedTask, NullLogger<TenantResolutionMiddleware>.Instance);
        var accessor = new ScopedTenantContextAccessor();

        await mw.InvokeAsync(httpAccessor.HttpContext, new[] { basePathStrategy }, lookupStore, accessor);

        accessor.TenantContext!.RequiredTenant.Should().BeSameAs(tenantInfo);
        await lookupStore.DidNotReceive().GetTenantAsync(Arg.Any<TenantId>(), Arg.Any<CancellationToken>());

        // 3. RouteTenantResolutionStrategy & TenantRouteConstraint fast-path TenantId and Guid values
        var routeCtx = new DefaultHttpContext();
        routeCtx.Request.RouteValues["tenantId"] = TenantAId;
        var routeAccessor = new HttpContextAccessor { HttpContext = routeCtx };
        var routeStrategy = new RouteTenantResolutionStrategy(routeAccessor);
        (await routeStrategy.ResolveTenantIdAsync()).Value.Should().Be(TenantAId);

        routeCtx.Request.RouteValues["tenantId"] = TenantAGuid;
        (await routeStrategy.ResolveTenantIdAsync()).Value.Should().Be(TenantAId);

        routeCtx.Request.RouteValues["tenantId"] = TenantId.Empty;
        (await routeStrategy.ResolveTenantIdAsync()).Error.Code.Should().Be("Tenant.InvalidId");

        routeCtx.Request.RouteValues["tenantId"] = Guid.Empty;
        (await routeStrategy.ResolveTenantIdAsync()).Error.Code.Should().Be("Tenant.InvalidId");

        var constraint = new TenantRouteConstraint();
        Assert.Throws<ArgumentNullException>(() => constraint.Match(null, null, null!, new RouteValueDictionary(), RouteDirection.IncomingRequest));
        Assert.Throws<ArgumentNullException>(() => constraint.Match(null, null, "tenant", null!, RouteDirection.IncomingRequest));
        constraint.Match(null, null, "tenant", new RouteValueDictionary { ["tenant"] = TenantAId }, RouteDirection.UrlGeneration).Should().BeTrue();
        constraint.Match(null, null, "tenant", new RouteValueDictionary { ["tenant"] = TenantId.Empty }, RouteDirection.UrlGeneration).Should().BeFalse();
        constraint.Match(null, null, "tenant", new RouteValueDictionary { ["tenant"] = TenantAGuid }, RouteDirection.UrlGeneration).Should().BeTrue();
        constraint.Match(null, null, "tenant", new RouteValueDictionary { ["tenant"] = Guid.Empty }, RouteDirection.UrlGeneration).Should().BeFalse();
    }

    [Fact]
    public async Task MT_ADV_020_EndpointFilters_HonorAllowAnonymousTenantAndChildPlaneOverrides()
    {
        // 1. RequireTenantFilter honors AllowAnonymousTenantAttribute on child endpoint of MapGroup
        var requireTenantFilter = new RequireTenantFilter();
        var anonHttpCtx = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().BuildServiceProvider()
        };
        anonHttpCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()),
            "group-child-health"));

        var filterCtx = new DefaultEndpointFilterInvocationContext(anonHttpCtx);
        var filterResult = await requireTenantFilter.InvokeAsync(filterCtx, _ => ValueTask.FromResult<object?>("healthy"));
        filterResult.Should().Be("healthy");

        // 2. RequireExecutionPlaneFilter honors child route RequireExecutionPlaneAttribute widening parent group's filter
        var mpAccessor = new AmbientMultiPlaneContextAccessor();
        using var sp = new ServiceCollection()
            .AddSingleton<IMultiPlaneContextAccessor>(mpAccessor)
            .BuildServiceProvider();

        var parentGroupFilter = new RequireExecutionPlaneFilter(ExecutionPlane.Tenant);
        var childWidenedHttpCtx = new DefaultHttpContext { RequestServices = sp };
        childWidenedHttpCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(
                new RequireExecutionPlaneAttribute(ExecutionPlane.Tenant), // parent group metadata
                new RequireExecutionPlaneAttribute(ExecutionPlane.Tenant, ExecutionPlane.M2M)), // child override metadata
            "group-child-m2m-sync"));

        using (mpAccessor.BeginScope(MultiPlaneExecutionContext.ForM2M(TenantAId, ServicePrincipalGuid)))
        {
            var planeResult = await parentGroupFilter.InvokeAsync(
                new DefaultEndpointFilterInvocationContext(childWidenedHttpCtx),
                _ => ValueTask.FromResult<object?>("m2m-allowed"));

            planeResult.Should().Be("m2m-allowed");
        }
    }

    [Fact]
    public async Task MT_ADV_022_SignalRTenantIsolation_TenantPrefixedGroups_UnpinnedBranchValidator_AndHubFilterDeactivation()
    {
        // 1. Tenant-prefixed group formatters prevent B2B multi-tenant user/company broadcast collisions
        SignalRTenantIsolation.TenantUserGroup(TenantAId, UserAGuid)
            .Should().Be($"tenant:{TenantAGuid:D}:user:{UserAGuid:D}");
        SignalRTenantIsolation.TenantCompanyGroup(TenantAId, CompanyAGuid)
            .Should().Be($"tenant:{TenantAGuid:D}:company:{CompanyAGuid:D}");
        SignalRTenantIsolation.TenantCompanyBranchGroup(TenantAId, CompanyAGuid, BranchAGuid)
            .Should().Be($"tenant:{TenantAGuid:D}:company:{CompanyAGuid:D}:branch:{BranchAGuid:D}");

        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantUserGroup(TenantId.Empty, UserAGuid));
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantUserGroup(TenantAId, Guid.Empty));
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantCompanyGroup(TenantId.Empty, CompanyAGuid));
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantCompanyGroup(TenantAId, Guid.Empty));
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantCompanyBranchGroup(TenantId.Empty, CompanyAGuid, BranchAGuid));
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantCompanyBranchGroup(TenantAId, Guid.Empty, BranchAGuid));
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantCompanyBranchGroup(TenantAId, CompanyAGuid, Guid.Empty));

        // 2. ValidateHubCallerScopeAsync fails closed on unpinned branch requests unless IBranchScopeValidator approves
        var unpinnedCaller = MultiPlaneExecutionContext.ForHoldingCompany(TenantAId, CompanyAGuid, userId: UserAGuid, branchId: null);
        (await SignalRTenantIsolation.ValidateHubCallerScopeAsync(unpinnedCaller, branchValidator: null, requestedBranchId: BranchAGuid))
            .Error.Code.Should().Be("SignalR.BranchValidatorMissing");

        var branchValidator = Substitute.For<IBranchScopeValidator>();
        branchValidator.IsBranchAuthorizedAsync(TenantAId, CompanyAGuid, BranchAGuid, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(true));
        branchValidator.IsBranchAuthorizedAsync(TenantAId, CompanyAGuid, BranchBGuid, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(false));

        (await SignalRTenantIsolation.ValidateHubCallerScopeAsync(unpinnedCaller, branchValidator, requestedBranchId: BranchAGuid))
            .IsSuccess.Should().BeTrue();
        (await SignalRTenantIsolation.ValidateHubCallerScopeAsync(unpinnedCaller, branchValidator, requestedBranchId: BranchBGuid))
            .Error.Code.Should().Be("SignalR.BranchForbidden");

        // 3. MultiTenantSignalRHubFilter + AddMultiTenantSignalR DI registration, per-invocation scope, and mid-connection deactivation
        var store = new InMemoryTenantStore();
        store.AddOrUpdate(new TenantInfo(TenantAId, "acme", isActive: true));

        var services = new ServiceCollection();
        services.AddSingleton<ITenantStore>(store);
        services.AddMultiTenantSignalR();

        using var rootSp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var hubOptions = rootSp.GetRequiredService<IOptions<HubOptions>>().Value;
        var hubFilter = rootSp.GetRequiredService<MultiTenantSignalRHubFilter>();
        hubOptions.Should().NotBeNull();

        var callerPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim("tenant_id", TenantAGuid.ToString("D")),
                new Claim("company_id", CompanyAGuid.ToString("D")),
                new Claim("sub", UserAGuid.ToString("D"))
            },
            "Bearer"));

        var callerContext = new TestHubCallerContext("conn-1", callerPrincipal);
        using var dummyHub = new TestSignalRHub();

        // OnConnectedAsync succeeds and populates scoped ITenantContext + IMultiPlaneContext
        using (var connectScope = rootSp.CreateScope())
        {
            var lifetimeCtx = new HubLifetimeContext(callerContext, connectScope.ServiceProvider, dummyHub);
            ITenantContext? observedOnConnect = null;
            await hubFilter.OnConnectedAsync(lifetimeCtx, ctx =>
            {
                observedOnConnect = ctx.ServiceProvider.GetRequiredService<ITenantContext>();
                return Task.CompletedTask;
            });

            observedOnConnect.Should().NotBeNull();
            observedOnConnect!.IsResolved.Should().BeTrue();
            observedOnConnect.RequiredTenant.Id.Should().Be(TenantAId);
        }

        // InvokeMethodAsync #1 (fresh SignalR DI scope!) re-hydrates ITenantContext & IMultiPlaneContext
        var methodInfo = typeof(TestSignalRHub).GetMethod(nameof(TestSignalRHub.Ping))!;
        using (var invokeScope1 = rootSp.CreateScope())
        {
            var invCtx1 = new HubInvocationContext(callerContext, invokeScope1.ServiceProvider, dummyHub, methodInfo, Array.Empty<object?>());
            var result1 = await hubFilter.InvokeMethodAsync(invCtx1, ctx =>
            {
                var scopedTenant = ctx.ServiceProvider.GetRequiredService<ITenantContext>();
                var scopedMp = ctx.ServiceProvider.GetRequiredService<IMultiPlaneContext>();
                scopedMp.TenantId.Should().Be(TenantAId);
                scopedMp.CompanyId.Should().Be(CompanyAGuid);
                return ValueTask.FromResult<object?>(scopedTenant.RequiredTenant.Name);
            });

            result1.Should().Be("acme");
            callerContext.WasAborted.Should().BeFalse();
        }

        // Mid-connection deactivation: suspend Tenant A in store!
        store.AddOrUpdate(new TenantInfo(TenantAId, "acme", isActive: false));

        // InvokeMethodAsync #2 immediately detects IsActive == false, aborts WebSocket, and throws HubException!
        using (var invokeScope2 = rootSp.CreateScope())
        {
            var invCtx2 = new HubInvocationContext(callerContext, invokeScope2.ServiceProvider, dummyHub, methodInfo, Array.Empty<object?>());
            var hubMethodExecuted = false;
            Func<Task> actDeactivated = async () => await hubFilter.InvokeMethodAsync(invCtx2, _ =>
            {
                hubMethodExecuted = true;
                return ValueTask.FromResult<object?>("should-not-run");
            });

            await actDeactivated.Should().ThrowAsync<HubException>().WithMessage("*inactive*");
            hubMethodExecuted.Should().BeFalse();
            callerContext.WasAborted.Should().BeTrue();
        }

        // OnDisconnectedAsync still runs cleanup safely without throwing after abort
        using (var disconnectScope = rootSp.CreateScope())
        {
            var disconnectCtx = new HubLifetimeContext(callerContext, disconnectScope.ServiceProvider, dummyHub);
            var disconnectRan = false;
            await hubFilter.OnDisconnectedAsync(disconnectCtx, null, (_, _) =>
            {
                disconnectRan = true;
                return Task.CompletedTask;
            });
            disconnectRan.Should().BeTrue();
        }
    }

    [Fact]
    public async Task MT_ADV_029_031_PerTenantOptions_ValidateScopes_DynamicRequestIsolation_TryRemoveTenantId_AndConcurrency()
    {
        var services = new ServiceCollection();
        services.AddAspNetCoreMultiTenancy();
        services.AddPerTenantOptions<SamplePerTenantSettings, TenantInfo>((opts, tenant) =>
        {
            opts.EndpointUrl = $"https://{tenant.Name}.api.internal";
        });

        using var rootSp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var httpAccessor = rootSp.GetRequiredService<IHttpContextAccessor>();
        var monitor = rootSp.GetRequiredService<IOptionsMonitor<SamplePerTenantSettings>>();
        var cache = (TenantOptionsCache<SamplePerTenantSettings, TenantInfo>)rootSp.GetRequiredService<IOptionsMonitorCache<SamplePerTenantSettings>>();

        // Root/unscoped request sees unconfigured default
        monitor.CurrentValue.EndpointUrl.Should().Be("https://default.internal");

        // Request 1 (Tenant A)
        using (var scopeA = rootSp.CreateScope())
        {
            scopeA.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext =
                TenantContext.Create(new TenantInfo(TenantAId, "acme"));
            httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = scopeA.ServiceProvider };

            monitor.CurrentValue.EndpointUrl.Should().Be("https://acme.api.internal");
        }

        // Request 2 (Tenant B)
        using (var scopeB = rootSp.CreateScope())
        {
            scopeB.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext =
                TenantContext.Create(new TenantInfo(TenantBId, "globex"));
            httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = scopeB.ServiceProvider };

            monitor.CurrentValue.EndpointUrl.Should().Be("https://globex.api.internal");
        }

        // Out-of-band administrative invalidation via TryRemove(TenantId) outside any tenant HttpContext!
        httpAccessor.HttpContext = null;
        cache.TryRemove(TenantId.Empty).Should().BeFalse();
        cache.TryRemove(TenantAId).Should().BeTrue();
        cache.TryRemove(TenantAId).Should().BeFalse();

        // Concurrent GetOrAdd + Clear + TryRemove stress test
        var workers = new Task[16];
        for (var i = 0; i < workers.Length; i++)
        {
            var workerIndex = i;
            workers[i] = Task.Run(() =>
            {
                for (var iter = 0; iter < 100; iter++)
                {
                    if (workerIndex % 5 == 0)
                    {
                        cache.Clear();
                    }
                    else
                    {
                        _ = cache.GetOrAdd($"named-{iter % 8}", () => new SamplePerTenantSettings());
                        if (iter % 7 == 0)
                        {
                            cache.TryRemove($"named-{iter % 8}");
                        }
                    }
                }
            });
        }

        await Task.WhenAll(workers);
    }

    [Fact]
    public async Task E2E_02_EnterpriseM2MAndVerifiedGatewayPipeline_EnforcesExactMatchAnd409Conflict()
    {
        var store = new InMemoryTenantStore(new[]
        {
            new TenantInfo(TenantAId, "acme"),
            new TenantInfo(TenantBId, "globex")
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ITenantStore>(store);
        services.AddAspNetCoreMultiTenancy(o => o.WriteProblemDetailsOnConflict = true);
        services.AddMultiPlaneAspNetCore(o =>
        {
            // Gateway strips external headers and injects verified X-Tenant-ID + X-Gateway-Secret
            o.UntrustedHeadersToStrip = ["X-Company-ID", "X-Plane", "X-Execution-Plane", "X-User-Id", "X-Service-Principal-Id"];
        });
        services.AddInternalHeaderTenantResolution("m2m-gateway-hmac-secret-99");

        using var rootSp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        async Task<(int StatusCode, IMultiPlaneContext? PlaneCtx, ITenantContext? TenantCtx)> ExecuteM2MPipelineAsync(
            TenantId jwtTenantId,
            TenantId gatewayHeaderTenantId)
        {
            using var scope = rootSp.CreateScope();
            var sp = scope.ServiceProvider;
            var httpAccessor = sp.GetRequiredService<IHttpContextAccessor>();
            var mpAccessor = sp.GetRequiredService<IMultiPlaneContextAccessor>();
            var tenantAccessor = sp.GetRequiredService<ITenantContextAccessor>();
            var strategies = sp.GetServices<ITenantResolutionStrategy>();

            IMultiPlaneContext? capturedMp = null;
            ITenantContext? capturedTenant = null;

            var tenantMw = new TenantResolutionMiddleware(
                _ =>
                {
                    capturedMp = mpAccessor.Current;
                    capturedTenant = tenantAccessor.TenantContext;
                    return Task.CompletedTask;
                },
                NullLogger<TenantResolutionMiddleware>.Instance,
                sp.GetRequiredService<IOptions<TenantResolutionMiddlewareOptions>>());

            var mpMw = new MultiPlaneContextMiddleware(
                ctx => tenantMw.InvokeAsync(ctx, strategies, store, tenantAccessor),
                NullLogger<MultiPlaneContextMiddleware>.Instance,
                sp.GetRequiredService<IOptions<MultiPlaneAspNetCoreOptions>>());

            var ctx = new DefaultHttpContext
            {
                RequestServices = sp,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[]
                    {
                        new Claim("plane", "M2M"),
                        new Claim("tenant_id", jwtTenantId.Value.ToString("D")),
                        new Claim("sp_id", ServicePrincipalGuid.ToString("D"))
                    },
                    "Bearer"))
            };
            ctx.Response.Body = new MemoryStream();
            ctx.Request.Headers["X-Gateway-Secret"] = "m2m-gateway-hmac-secret-99";
            ctx.Request.Headers["X-Tenant-ID"] = gatewayHeaderTenantId.Value.ToString("D");
            httpAccessor.HttpContext = ctx;

            await mpMw.InvokeAsync(ctx, mpAccessor);
            return (ctx.Response.StatusCode, capturedMp, capturedTenant);
        }

        // 1. Consistent M2M JWT + Verified Gateway Header -> 200 OK
        var ok = await ExecuteM2MPipelineAsync(TenantAId, TenantAId);
        ok.StatusCode.Should().Be(StatusCodes.Status200OK);
        ok.PlaneCtx!.Plane.Should().Be(ExecutionPlane.M2M);
        ok.PlaneCtx.UserId.Should().BeNull();
        ok.PlaneCtx.ServicePrincipalId.Should().Be(ServicePrincipalGuid);
        ok.TenantCtx!.RequiredTenant.Id.Should().Be(TenantAId);

        // 2. Conflicting M2M JWT (Tenant A) vs Verified Gateway Header (Tenant B) -> 409 Conflict
        var conflict = await ExecuteM2MPipelineAsync(TenantAId, TenantBId);
        conflict.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        conflict.TenantCtx.Should().BeNull();
    }

    [Fact]
    public async Task E2E_03_MultiSubdomainSignalRAndDeactivation_BlocksHttpAndAbortsLiveHubImmediately()
    {
        var store = new InMemoryTenantStore(new[]
        {
            new TenantInfo(TenantAId, "acme", isActive: true),
            new TenantInfo(TenantBId, "globex", isActive: true)
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ITenantStore>(store);
        services.AddSingleton<ITenantLookupStore>(store);
        services.AddMultiTenantSignalR();
        services.AddHostNameTenantStrategy(o =>
        {
            o.BaseDomain = "saas.io";
            o.ExcludedSubdomains.Add("www");
        });

        using var rootSp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var hubFilter = rootSp.GetRequiredService<MultiTenantSignalRHubFilter>();
        using var hub = new TestSignalRHub();
        var methodInfo = typeof(TestSignalRHub).GetMethod(nameof(TestSignalRHub.Ping))!;

        // Step 1: Handshake HTTP request to acme.saas.io resolves Tenant A via subdomain
        using var handshakeScope = rootSp.CreateScope();
        var httpAccessor = handshakeScope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var handshakeHttpCtx = new DefaultHttpContext { RequestServices = handshakeScope.ServiceProvider };
        handshakeHttpCtx.Request.Host = new HostString("acme.saas.io");
        handshakeHttpCtx.Response.Body = new MemoryStream();
        httpAccessor.HttpContext = handshakeHttpCtx;

        var mw = new TenantResolutionMiddleware(
            _ => Task.CompletedTask,
            NullLogger<TenantResolutionMiddleware>.Instance,
            handshakeScope.ServiceProvider.GetRequiredService<IOptions<TenantResolutionMiddlewareOptions>>());

        await mw.InvokeAsync(
            handshakeHttpCtx,
            handshakeScope.ServiceProvider.GetServices<ITenantResolutionStrategy>(),
            store,
            handshakeScope.ServiceProvider.GetRequiredService<ITenantContextAccessor>());

        handshakeHttpCtx.Response.StatusCode.Should().Be(StatusCodes.Status200OK);

        // Step 2: SignalR WebSocket connects using that handshake HttpContext
        var wsPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("tenant_id", TenantAGuid.ToString("D")), new Claim("sub", UserAGuid.ToString("D")) },
            "Cookies"));
        var callerCtx = new TestHubCallerContext("ws-acme-1", wsPrincipal, handshakeHttpCtx);

        await hubFilter.OnConnectedAsync(
            new HubLifetimeContext(callerCtx, handshakeScope.ServiceProvider, hub),
            _ => Task.CompletedTask);

        // Step 3: Deactivate acme mid-session while globex stays active!
        store.AddOrUpdate(new TenantInfo(TenantAId, "acme", isActive: false));

        // Step 4: Next SignalR hub invocation on acme aborts immediately, while HTTP to acme returns 403 and globex returns 200!
        using (var postDeactivationHubScope = rootSp.CreateScope())
        {
            var invCtx = new HubInvocationContext(callerCtx, postDeactivationHubScope.ServiceProvider, hub, methodInfo, Array.Empty<object?>());
            Func<Task> invokeAcme = async () => await hubFilter.InvokeMethodAsync(invCtx, _ => ValueTask.FromResult<object?>("ok"));
            await invokeAcme.Should().ThrowAsync<HubException>();
            callerCtx.WasAborted.Should().BeTrue();
        }

        using (var acmeHttpScope = rootSp.CreateScope())
        {
            var acmeCtx = new DefaultHttpContext { RequestServices = acmeHttpScope.ServiceProvider };
            acmeCtx.Request.Host = new HostString("acme.saas.io");
            acmeCtx.Response.Body = new MemoryStream();
            acmeHttpScope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = acmeCtx;

            await mw.InvokeAsync(
                acmeCtx,
                acmeHttpScope.ServiceProvider.GetServices<ITenantResolutionStrategy>(),
                store,
                acmeHttpScope.ServiceProvider.GetRequiredService<ITenantContextAccessor>());

            acmeCtx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        }

        using (var globexHttpScope = rootSp.CreateScope())
        {
            var globexCtx = new DefaultHttpContext { RequestServices = globexHttpScope.ServiceProvider };
            globexCtx.Request.Host = new HostString("globex.saas.io");
            globexCtx.Response.Body = new MemoryStream();
            globexHttpScope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = globexCtx;

            await mw.InvokeAsync(
                globexCtx,
                globexHttpScope.ServiceProvider.GetServices<ITenantResolutionStrategy>(),
                store,
                globexHttpScope.ServiceProvider.GetRequiredService<ITenantContextAccessor>());

            globexCtx.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
            globexHttpScope.ServiceProvider.GetRequiredService<ITenantContext>().RequiredTenant.Id.Should().Be(TenantBId);
        }
    }

    [Fact]
    public async Task E2E_04_ControlPlaneEndpointWithAllowAnonymousTenant_EnforcesStrictControlPlaneIsolation()
    {
        var store = new InMemoryTenantStore(new[] { new TenantInfo(TenantAId, "acme") });
        var mpAccessor = new AmbientMultiPlaneContextAccessor();

        var controlEndpoint = new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(
                new AllowAnonymousTenantAttribute(),
                new RequireExecutionPlaneAttribute(ExecutionPlane.Control)),
            "POST /control/tenants/suspend");

        async Task<(int StatusCode, ExecutionPlane ActivePlane, bool TenantResolved)> ExecuteControlPipelineAsync(ClaimsPrincipal? principal)
        {
            var activePlane = ExecutionPlane.Unspecified;
            var tenantResolved = false;
            var tenantAccessor = new ScopedTenantContextAccessor();
            var filter = new RequireExecutionPlaneFilter(ExecutionPlane.Control);

            using var sp = new ServiceCollection()
                .AddSingleton<ITenantStore>(store)
                .AddSingleton<IMultiPlaneContextAccessor>(mpAccessor)
                .AddSingleton<ITenantContextAccessor>(tenantAccessor)
                .BuildServiceProvider();

            var tenantMw = new TenantResolutionMiddleware(
                async httpCtx =>
                {
                    var filterRes = await filter.InvokeAsync(
                        new DefaultEndpointFilterInvocationContext(httpCtx),
                        _ =>
                        {
                            activePlane = mpAccessor.Current.Plane;
                            tenantResolved = tenantAccessor.TenantContext?.IsResolved == true;
                            return ValueTask.FromResult<object?>("suspended");
                        });

                    if (filterRes is ProblemHttpResult problem)
                    {
                        httpCtx.Response.StatusCode = problem.StatusCode;
                    }
                },
                NullLogger<TenantResolutionMiddleware>.Instance,
                Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions { RequireTenant = true }));

            var mpMw = new MultiPlaneContextMiddleware(
                httpCtx => tenantMw.InvokeAsync(httpCtx, Array.Empty<ITenantResolutionStrategy>(), store, tenantAccessor),
                NullLogger<MultiPlaneContextMiddleware>.Instance);

            var ctx = new DefaultHttpContext
            {
                RequestServices = sp,
                User = principal ?? new ClaimsPrincipal()
            };
            ctx.Response.Body = new MemoryStream();
            ctx.SetEndpoint(controlEndpoint);

            await mpMw.InvokeAsync(ctx, mpAccessor);
            return (ctx.Response.StatusCode, activePlane, tenantResolved);
        }

        // 1. Unauthenticated -> 401
        (await ExecuteControlPipelineAsync(null)).StatusCode.Should().Be(StatusCodes.Status401Unauthorized);

        // 2. Tenant plane user -> 403
        var tenantUser = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("plane", "TENANT"), new Claim("tenant_id", TenantAGuid.ToString("D")) },
            "Bearer"));
        (await ExecuteControlPipelineAsync(tenantUser)).StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // 3. M2M service principal -> 403
        var m2mUser = new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim("plane", "M2M"),
                new Claim("tenant_id", TenantAGuid.ToString("D")),
                new Claim("sp_id", ServicePrincipalGuid.ToString("D"))
            },
            "Bearer"));
        (await ExecuteControlPipelineAsync(m2mUser)).StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // 4. Bootstrap token over HTTP -> 403
        var bootstrapUser = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("plane", "BOOTSTRAP") }, "Bearer"));
        (await ExecuteControlPipelineAsync(bootstrapUser)).StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // 5. Clean Control plane operator -> 200 OK with ExecutionPlane.Control and zero tenant contamination
        var controlOperator = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("plane", "CONTROL"), new Claim("sub", UserAGuid.ToString("D")) },
            "ControlOidc"));
        var ok = await ExecuteControlPipelineAsync(controlOperator);
        ok.StatusCode.Should().Be(StatusCodes.Status200OK);
        ok.ActivePlane.Should().Be(ExecutionPlane.Control);
        ok.TenantResolved.Should().BeFalse();
    }

    private static JsonDocument ReadJsonBody(HttpContext context)
    {
        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        var raw = reader.ReadToEnd();
        return JsonDocument.Parse(raw);
    }

    private sealed class SamplePerTenantSettings
    {
        public string EndpointUrl { get; set; } = "https://default.internal";
    }

    private sealed class TestSignalRHub : Hub
    {
        public string Ping() => "pong";
    }

    private sealed class TestHttpContextFeature : IHttpContextFeature
    {
        public HttpContext? HttpContext { get; set; }
    }

    private sealed class TestHubCallerContext : HubCallerContext, IDisposable
    {
        private readonly FeatureCollection _features = new();
        private readonly Dictionary<object, object?> _items = new();
        private readonly CancellationTokenSource _cts = new();

        public TestHubCallerContext(string connectionId, ClaimsPrincipal? user, HttpContext? handshakeHttpContext = null)
        {
            ConnectionId = connectionId;
            User = user;
            if (handshakeHttpContext is not null)
            {
                _features.Set<IHttpContextFeature>(new TestHttpContextFeature { HttpContext = handshakeHttpContext });
            }
        }

        public bool WasAborted { get; private set; }

        public override string ConnectionId { get; }

        public override string? UserIdentifier => User?.FindFirst("sub")?.Value;

        public override ClaimsPrincipal? User { get; }

        public override IDictionary<object, object?> Items => _items;

        public override IFeatureCollection Features => _features;

        public override CancellationToken ConnectionAborted => _cts.Token;

        public override void Abort()
        {
            WasAborted = true;
            _cts.Cancel();
        }

        public void Dispose() => _cts.Dispose();
    }

    private sealed class AnonymousSignalRHub : Hub
    {
        [AllowAnonymousTenant]
        public string PublicPing() => "anon-pong";

        public string ProtectedPing() => "protected-pong";
    }

    [Fact]
    public async Task SignalRHubFilter_And_MultiPlaneMiddleware_BranchExhaustiveAdversarialCases()
    {
        var store = new InMemoryTenantStore();
        store.AddOrUpdate(new TenantInfo(TenantAId, "acme", isActive: true));
        store.AddOrUpdate(new TenantInfo(TenantBId, "globex", isActive: false));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAspNetCoreMultiTenancy();
        services.AddMultiTenantSignalR();
        services.AddSingleton<ITenantStore>(store);
        services.AddSingleton<ITenantLookupStore>(store);
        using var rootSp = services.BuildServiceProvider();

        var filter = new MultiTenantSignalRHubFilter(Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
        {
            FailOnStoreMiss = false,
            RejectInactiveTenants = true
        }));
        using var hub = new AnonymousSignalRHub();
        var anonMethod = typeof(AnonymousSignalRHub).GetMethod(nameof(AnonymousSignalRHub.PublicPing))!;
        var protMethod = typeof(AnonymousSignalRHub).GetMethod(nameof(AnonymousSignalRHub.ProtectedPing))!;

        // 1. Conflicting GUID claims & conflicting slug claims in SignalR principal -> HubException
        var conflictGuidUser = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("tid", TenantAGuid.ToString("D")), new Claim("tenant", TenantBGuid.ToString("D"))], "Bearer"));
        using (var c1 = new TestHubCallerContext("c1", conflictGuidUser))
        using (var s1 = rootSp.CreateScope())
        {
            Func<Task> act = async () => await filter.InvokeMethodAsync(new HubInvocationContext(c1, s1.ServiceProvider, hub, protMethod, []), _ => ValueTask.FromResult<object?>(null));
            await act.Should().ThrowAsync<HubException>().WithMessage("*multiple conflicting tenant claims*");
        }

        var conflictSlugUser = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("tid", "acme"), new Claim("tenant", "globex")], "Bearer"));
        using (var c2 = new TestHubCallerContext("c2", conflictSlugUser))
        using (var s2 = rootSp.CreateScope())
        {
            Func<Task> act = async () => await filter.InvokeMethodAsync(new HubInvocationContext(c2, s2.ServiceProvider, hub, protMethod, []), _ => ValueTask.FromResult<object?>(null));
            await act.Should().ThrowAsync<HubException>().WithMessage("*multiple conflicting tenant claims*");
        }

        // 2. Claim GUID conflicts with pinned connectionTenantId -> HubException
        var tenantBUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TenantBGuid.ToString("D"))], "Bearer"));
        using (var c3 = new TestHubCallerContext("c3", tenantBUser))
        using (var s3 = rootSp.CreateScope())
        {
            c3.Items["__MultiTenancy_SignalR_TenantId"] = TenantAId;
            Func<Task> act = async () => await filter.InvokeMethodAsync(new HubInvocationContext(c3, s3.ServiceProvider, hub, protMethod, []), _ => ValueTask.FromResult<object?>(null));
            await act.Should().ThrowAsync<HubException>().WithMessage("*conflicts with connection tenant scope*");
        }

        // 3. Slug claim resolved via ITenantLookupStore + active OnDisconnectedAsync re-hydration
        var slugUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "acme")], "Bearer"));
        using (var c4 = new TestHubCallerContext("c4", slugUser))
        {
            using (var s4 = rootSp.CreateScope())
            {
                var res = await filter.InvokeMethodAsync(new HubInvocationContext(c4, s4.ServiceProvider, hub, protMethod, []), ctx =>
                    ValueTask.FromResult<object?>(ctx.ServiceProvider.GetRequiredService<ITenantContext>().RequiredTenant.Id));
                res.Should().Be(TenantAId);
            }

            // Active tenant during OnDisconnectedAsync re-hydrates ITenantContext & IMultiPlaneContext!
            using (var s4Disc = rootSp.CreateScope())
            {
                ITenantContext? discTenant = null;
                await filter.OnDisconnectedAsync(new HubLifetimeContext(c4, s4Disc.ServiceProvider, hub), null, (ctx, _) =>
                {
                    discTenant = ctx.ServiceProvider.GetRequiredService<ITenantContext>();
                    return Task.CompletedTask;
                });
                discTenant!.IsResolved.Should().BeTrue();
                discTenant.RequiredTenant.Id.Should().Be(TenantAId);
            }

            // Slug mismatch against pinned tenant -> HubException
            c4.Items["__MultiTenancy_SignalR_TenantId"] = TenantAId;
            using var badSlugCtx = new TestHubCallerContext("c4b", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "wrong-slug")], "Bearer")));
            badSlugCtx.Items["__MultiTenancy_SignalR_TenantId"] = TenantAId;
            using (var s4Bad = rootSp.CreateScope())
            {
                Func<Task> act = async () => await filter.InvokeMethodAsync(new HubInvocationContext(badSlugCtx, s4Bad.ServiceProvider, hub, protMethod, []), _ => ValueTask.FromResult<object?>(null));
                await act.Should().ThrowAsync<HubException>().WithMessage("*conflicts with connection tenant scope*");
            }
        }

        // 4. [AllowAnonymousTenant] with unresolved, missing-in-store, and inactive tenant, vs non-anonymous rejection
        using (var anonUnresolved = new TestHubCallerContext("c5", null))
        using (var s5 = rootSp.CreateScope())
        {
            var anonRes = await filter.InvokeMethodAsync(new HubInvocationContext(anonUnresolved, s5.ServiceProvider, hub, anonMethod, []), _ => ValueTask.FromResult<object?>("ok"));
            anonRes.Should().Be("ok");

            Func<Task> actProt = async () => await filter.InvokeMethodAsync(new HubInvocationContext(anonUnresolved, s5.ServiceProvider, hub, protMethod, []), _ => ValueTask.FromResult<object?>("no"));
            await actProt.Should().ThrowAsync<HubException>().WithMessage("*valid resolved tenant context is required*");
        }

        var missingUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", Guid.NewGuid().ToString("D"))], "Bearer"));
        using (var cMiss = new TestHubCallerContext("c6", missingUser))
        using (var s6 = rootSp.CreateScope())
        {
            var missAnon = await filter.InvokeMethodAsync(new HubInvocationContext(cMiss, s6.ServiceProvider, hub, anonMethod, []), _ => ValueTask.FromResult<object?>("ok-miss"));
            missAnon.Should().Be("ok-miss");

            Func<Task> actMissProt = async () => await filter.InvokeMethodAsync(new HubInvocationContext(cMiss, s6.ServiceProvider, hub, protMethod, []), _ => ValueTask.FromResult<object?>("no"));
            await actMissProt.Should().ThrowAsync<HubException>();
        }

        var inactiveUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TenantBGuid.ToString("D"))], "Bearer"));
        using (var cInact = new TestHubCallerContext("c7", inactiveUser))
        using (var s7 = rootSp.CreateScope())
        {
            var inactAnon = await filter.InvokeMethodAsync(new HubInvocationContext(cInact, s7.ServiceProvider, hub, anonMethod, []), _ => ValueTask.FromResult<object?>("ok-inact"));
            inactAnon.Should().Be("ok-inact");
        }

        // 5. Storeless service provider: slug rejected, GUID synthesized cleanly
        var storelessServices = new ServiceCollection();
        storelessServices.AddAspNetCoreMultiTenancy();
        using var storelessSp = storelessServices.BuildServiceProvider();
        using (var cNoStoreSlug = new TestHubCallerContext("c8", slugUser))
        using (var s8 = storelessSp.CreateScope())
        {
            cNoStoreSlug.Items["__MultiTenancy_SignalR_TenantId"] = TenantAId;
            Func<Task> act = async () => await filter.InvokeMethodAsync(new HubInvocationContext(cNoStoreSlug, s8.ServiceProvider, hub, protMethod, []), _ => ValueTask.FromResult<object?>(null));
            await act.Should().ThrowAsync<HubException>().WithMessage("*without a registered ITenantStore*");
        }

        var guidUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TenantAGuid.ToString("D"))], "Bearer"));
        using (var cNoStoreGuid = new TestHubCallerContext("c9", guidUser))
        using (var s9 = storelessSp.CreateScope())
        {
            var okGuid = await filter.InvokeMethodAsync(new HubInvocationContext(cNoStoreGuid, s9.ServiceProvider, hub, protMethod, []), _ => ValueTask.FromResult<object?>("synthesized"));
            okGuid.Should().Be("synthesized");
        }

        // 6. MultiPlaneContextMiddleware conflicting plane/scope claims, unknown plane claim, Control contamination, and implicit M2M inference
        var mpMiddleware = new MultiPlaneContextMiddleware(
            _ => Task.CompletedTask,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MultiPlaneContextMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions { RejectInvalidPlaneOnAuthenticatedRequests = true }));

        async Task<int> RunMpAsync(ClaimsPrincipal principal)
        {
            using var reqScope = rootSp.CreateScope();
            var http = new DefaultHttpContext { RequestServices = reqScope.ServiceProvider, User = principal };
            http.Response.Body = new MemoryStream();
            await mpMiddleware.InvokeAsync(http, reqScope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>());
            return http.Response.StatusCode;
        }

        // Conflicting plane claims -> 403
        (await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT"), new Claim("plane", "CONTROL")], "Bearer")))).Should().Be(403);
        // Unrecognized plane claim -> 403
        (await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "ALIEN_PLANE")], "Bearer")))).Should().Be(403);
        // Conflicting company claims -> 403
        (await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT"), new Claim("tid", TenantAGuid.ToString("D")), new Claim("cid", CompanyAGuid.ToString("D")), new Claim("org_id", Guid.NewGuid().ToString("D"))], "Bearer")))).Should().Be(403);
        // Control plane contaminated with company claim -> 403
        (await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "CONTROL"), new Claim("cid", CompanyAGuid.ToString("D"))], "Bearer")))).Should().Be(403);

        // Implicit M2M plane inference when service_principal_id + tid are present without explicit plane claim -> 200
        IMultiPlaneContext? observedM2M = null;
        var m2mMiddleware = new MultiPlaneContextMiddleware(
            ctx =>
            {
                observedM2M = ctx.RequestServices.GetRequiredService<IMultiPlaneContext>();
                return Task.CompletedTask;
            },
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MultiPlaneContextMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions()));

        using (var m2mScope = rootSp.CreateScope())
        {
            var m2mHttp = new DefaultHttpContext
            {
                RequestServices = m2mScope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("tid", TenantAGuid.ToString("D")), new Claim("service_principal_id", Guid.NewGuid().ToString("D"))],
                    "Bearer"))
            };
            await m2mMiddleware.InvokeAsync(m2mHttp, m2mScope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>());
            observedM2M!.Plane.Should().Be(ExecutionPlane.M2M);
        }

        // 7. MultiPlaneContextMiddleware with RejectInvalidPlaneOnAuthenticatedRequests = false downgrades gracefully, while [RequireExecutionPlane] rejects unauthorized plane
        IMultiPlaneContext? downgradedObserved = null;
        var lenientMpMiddleware = new MultiPlaneContextMiddleware(
            ctx =>
            {
                downgradedObserved = ctx.RequestServices.GetRequiredService<IMultiPlaneContext>();
                return Task.CompletedTask;
            },
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MultiPlaneContextMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions { RejectInvalidPlaneOnAuthenticatedRequests = false }));

        using (var lenientScope = rootSp.CreateScope())
        {
            // Control plane contaminated with cid when RejectInvalidPlaneOnAuthenticatedRequests = false -> downgrades to Unspecified
            var ctrlContamHttp = new DefaultHttpContext
            {
                RequestServices = lenientScope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "CONTROL"), new Claim("cid", CompanyAGuid.ToString("D"))], "Bearer"))
            };
            await lenientMpMiddleware.InvokeAsync(ctrlContamHttp, lenientScope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>());
            downgradedObserved!.Plane.Should().Be(ExecutionPlane.Unspecified);

            // Explicit TENANT plane without tid when RejectInvalidPlaneOnAuthenticatedRequests = false -> downgrades to Unauthenticated
            var invalidTenantPlaneHttp = new DefaultHttpContext
            {
                RequestServices = lenientScope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT")], "Bearer"))
            };
            await lenientMpMiddleware.InvokeAsync(invalidTenantPlaneHttp, lenientScope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>());
            downgradedObserved!.IsAuthenticated.Should().BeFalse();

            // Unspecified plane with orphan cid when RejectInvalidPlaneOnAuthenticatedRequests = false vs true
            var orphanCidHttp = new DefaultHttpContext
            {
                RequestServices = lenientScope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("cid", CompanyAGuid.ToString("D"))], "Bearer"))
            };
            await lenientMpMiddleware.InvokeAsync(orphanCidHttp, lenientScope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>());
            downgradedObserved!.IsAuthenticated.Should().BeFalse();
        }

        // Unspecified plane with orphan cid when RejectInvalidPlaneOnAuthenticatedRequests = true -> 403
        (await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("cid", CompanyAGuid.ToString("D"))], "Bearer")))).Should().Be(403);

        // Endpoint carrying [RequireExecutionPlane(ExecutionPlane.Control)] rejects TENANT plane with 403
        using (var planeReqScope = rootSp.CreateScope())
        {
            var planeReqHttp = new DefaultHttpContext
            {
                RequestServices = planeReqScope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT"), new Claim("tid", TenantAGuid.ToString("D"))], "Bearer"))
            };
            planeReqHttp.Response.Body = new MemoryStream();
            planeReqHttp.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new RequireExecutionPlaneAttribute(ExecutionPlane.Control)), "ctrl-only"));
            await mpMiddleware.InvokeAsync(planeReqHttp, planeReqScope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>());
            planeReqHttp.Response.StatusCode.Should().Be(403);
        }

        // 8. TenantResolutionMiddleware: slug claim vs missing store ID -> 403 Tenant.SpoofingDetected; store Failure on [AllowAnonymousTenant] -> proceeds
        var failStore = NSubstitute.Substitute.For<ITenantStore>();
        var missingTid = TenantId.NewId();
        failStore.GetTenantAsync(missingTid, Arg.Any<CancellationToken>())
            .Returns(EricksonLopez.Result.Result.Failure<ITenantInfo>(TenantErrors.NotFound(missingTid)));
        var outageTid = TenantId.NewId();
        failStore.GetTenantAsync(outageTid, Arg.Any<CancellationToken>())
            .Returns(EricksonLopez.Result.Result.Failure<ITenantInfo>(EricksonLopez.Result.Error.Failure("Store.Down", "DB unreachable")));

        var trServices = new ServiceCollection();
        trServices.AddLogging();
        trServices.AddAspNetCoreMultiTenancy();
        trServices.AddSingleton<ITenantResolutionStrategy>(sp =>
            new EricksonLopez.MultiTenancy.AspNetCore.Strategies.HeaderTenantResolutionStrategy(sp.GetRequiredService<IHttpContextAccessor>()));
        trServices.AddSingleton(failStore);
        using var trSp = trServices.BuildServiceProvider();
        var trHttpAccessor = trSp.GetRequiredService<IHttpContextAccessor>();

        var trMiddleware = new TenantResolutionMiddleware(
            _ => Task.CompletedTask,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TenantResolutionMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions { FailOnStoreMiss = true }));

        using (var trScope1 = trSp.CreateScope())
        {
            var spoofHttp = new DefaultHttpContext
            {
                RequestServices = trScope1.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "acme-slug")], "Bearer"))
            };
            spoofHttp.Request.Headers["X-Tenant-ID"] = missingTid.Value.ToString("D");
            spoofHttp.Response.Body = new MemoryStream();
            trHttpAccessor.HttpContext = spoofHttp;
            await trMiddleware.InvokeAsync(
                spoofHttp,
                trScope1.ServiceProvider.GetServices<ITenantResolutionStrategy>(),
                failStore,
                trScope1.ServiceProvider.GetRequiredService<ITenantContextAccessor>());
            spoofHttp.Response.StatusCode.Should().Be(403);
        }

        var anonNextCalled = false;
        var trAnonMiddleware = new TenantResolutionMiddleware(
            _ => { anonNextCalled = true; return Task.CompletedTask; },
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TenantResolutionMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions { FailOnStoreMiss = true }));

        using (var trScope2 = trSp.CreateScope())
        {
            var outageAnonHttp = new DefaultHttpContext { RequestServices = trScope2.ServiceProvider };
            outageAnonHttp.Request.Headers["X-Tenant-ID"] = outageTid.Value.ToString("D");
            outageAnonHttp.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()), "anon-health"));
            trHttpAccessor.HttpContext = outageAnonHttp;
            await trAnonMiddleware.InvokeAsync(
                outageAnonHttp,
                trScope2.ServiceProvider.GetServices<ITenantResolutionStrategy>(),
                failStore,
                trScope2.ServiceProvider.GetRequiredService<ITenantContextAccessor>());
            anonNextCalled.Should().BeTrue();
        }

        // Non-anonymous endpoint on Store.Down -> 503 + conflicting slug claims + duplicate matching GUID claims + SuperAdmin override disabled
        using (var trScope3 = trSp.CreateScope())
        {
            var outageProtHttp = new DefaultHttpContext { RequestServices = trScope3.ServiceProvider };
            outageProtHttp.Request.Headers["X-Tenant-ID"] = outageTid.Value.ToString("D");
            outageProtHttp.Response.Body = new MemoryStream();
            trHttpAccessor.HttpContext = outageProtHttp;
            await trMiddleware.InvokeAsync(
                outageProtHttp,
                trScope3.ServiceProvider.GetServices<ITenantResolutionStrategy>(),
                failStore,
                trScope3.ServiceProvider.GetRequiredService<ITenantContextAccessor>());
            outageProtHttp.Response.StatusCode.Should().Be(503);
        }

        using (var trScope4 = trSp.CreateScope())
        {
            var conflictSlugsHttp = new DefaultHttpContext
            {
                RequestServices = trScope4.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "slug-1"), new Claim("tid", "slug-2")], "Bearer"))
            };
            conflictSlugsHttp.Response.Body = new MemoryStream();
            trHttpAccessor.HttpContext = conflictSlugsHttp;
            await trMiddleware.InvokeAsync(
                conflictSlugsHttp,
                trScope4.ServiceProvider.GetServices<ITenantResolutionStrategy>(),
                failStore,
                trScope4.ServiceProvider.GetRequiredService<ITenantContextAccessor>());
            conflictSlugsHttp.Response.StatusCode.Should().Be(403);
        }

        var noAdminOverrideMiddleware = new TenantResolutionMiddleware(
            _ => Task.CompletedTask,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TenantResolutionMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions { AllowSuperAdminCrossTenantOverride = false }));
        using (var trScope5 = trSp.CreateScope())
        {
            var superAdminSpoofHttp = new DefaultHttpContext
            {
                RequestServices = trScope5.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TenantAGuid.ToString("D")), new Claim("tid", TenantAGuid.ToString("N")), new Claim(ClaimTypes.Role, "SuperAdmin")], "Bearer"))
            };
            superAdminSpoofHttp.Request.Headers["X-Tenant-ID"] = TenantBGuid.ToString("D");
            superAdminSpoofHttp.Response.Body = new MemoryStream();
            trHttpAccessor.HttpContext = superAdminSpoofHttp;
            await noAdminOverrideMiddleware.InvokeAsync(
                superAdminSpoofHttp,
                [new EricksonLopez.MultiTenancy.AspNetCore.Strategies.HeaderTenantResolutionStrategy(trHttpAccessor)],
                store,
                trScope5.ServiceProvider.GetRequiredService<ITenantContextAccessor>());
            superAdminSpoofHttp.Response.StatusCode.Should().Be(403);
        }

        // Strategy & Options guards: MultiTenantSignalRHubOptionsSetup, ClaimTenantResolutionStrategy, InternalGatewayHeader, TenantOptionsCache, lenient conflicts
        var setupType = typeof(MultiTenantSignalRHubFilter).Assembly.GetType("EricksonLopez.MultiTenancy.AspNetCore.MultiTenantSignalRHubOptionsSetup")!;
        Action actNullSetup = () => Activator.CreateInstance(setupType, [null]);
        actNullSetup.Should().Throw<System.Reflection.TargetInvocationException>().WithInnerException<ArgumentNullException>();
        _ = new MultiTenantSignalRHubFilter(null);
        Assert.Throws<ArgumentNullException>(() => new EricksonLopez.MultiTenancy.AspNetCore.Strategies.ClaimTenantResolutionStrategy(null!));

        var customClaimHttpAcc = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("custom_tid", "slug-a"), new Claim("custom_tid", "slug-b")], "Bearer"))
            }
        };
        var customClaimStrat = new EricksonLopez.MultiTenancy.AspNetCore.Strategies.ClaimTenantResolutionStrategy(customClaimHttpAcc, "custom_tid");
        (await customClaimStrat.ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        customClaimHttpAcc.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("custom_tid", TenantAGuid.ToString("D")), new Claim("custom_tid", TenantAGuid.ToString("N"))], "Bearer"))
        };
        (await customClaimStrat.ResolveTenantIdAsync()).Value.Should().Be(TenantAId);

        var gwAcc = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        gwAcc.HttpContext.Request.Headers["X-Tenant-ID"] = TenantAGuid.ToString("D");
        gwAcc.HttpContext.Request.Headers["X-Gateway-Secret"] = new string('s', 5000);
        var gwStrat = new EricksonLopez.MultiTenancy.AspNetCore.Strategies.InternalGatewayHeaderTenantResolutionStrategy(
            gwAcc,
            "0123456789abcdef0123456789abcdef",
            headerName: "",
            secretHeaderName: "");
        (await gwStrat.ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        var optCache = new TenantOptionsCache<SamplePerTenantSettings, TenantInfo>(gwAcc, maxCapacity: 0);
        optCache.TryRemove(TenantAId, name: null).Should().BeFalse();

        // Lenient MultiPlaneContextMiddleware conflicts (lines 140, 206, 207, 225, 553)
        using (var lenientConflictScope = rootSp.CreateScope())
        {
            var lcHttp = new DefaultHttpContext
            {
                RequestServices = lenientConflictScope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim("plane", "TENANT"),
                    new Claim("plane", "M2M"),
                    new Claim("tid", Guid.Empty.ToString("D")),
                    new Claim("cid", CompanyAGuid.ToString("D")),
                    new Claim("org_id", Guid.NewGuid().ToString("D")),
                    new Claim("service_principal_id", Guid.NewGuid().ToString("D")),
                    new Claim("service_principal_id", Guid.NewGuid().ToString("D")),
                    new Claim("bid", Guid.NewGuid().ToString("D")),
                    new Claim("bid", Guid.NewGuid().ToString("D"))
                ], "Bearer"))
            };
            await lenientMpMiddleware.InvokeAsync(lcHttp, lenientConflictScope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>());
        }

        // Anonymous SignalR OnConnectedAsync with null principal & HasStarted response guard on MultiPlaneContextMiddleware
        using (var anonConnCaller = new TestHubCallerContext("c-anon-connect", null))
        using (var anonConnScope = rootSp.CreateScope())
        using (var classAnonHub = new ClassLevelAnonymousSignalRHub())
        {
            var connectedRan = false;
            await filter.OnConnectedAsync(new HubLifetimeContext(anonConnCaller, anonConnScope.ServiceProvider, classAnonHub), _ =>
            {
                connectedRan = true;
                return Task.CompletedTask;
            });
            connectedRan.Should().BeTrue();
        }

        using (var startedScope = rootSp.CreateScope())
        {
            var startedHttp = new DefaultHttpContext
            {
                RequestServices = startedScope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "BOOTSTRAP")], "Bearer"))
            };
            startedHttp.Features.Set<IHttpResponseFeature>(new AlreadyStartedResponseFeature());
            await mpMiddleware.InvokeAsync(startedHttp, startedScope.ServiceProvider.GetRequiredService<IMultiPlaneContextAccessor>());
        }
    }

    [AllowAnonymousTenant]
    private sealed class ClassLevelAnonymousSignalRHub : Hub
    {
    }

    private sealed class AlreadyStartedResponseFeature : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = 200;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }
}
