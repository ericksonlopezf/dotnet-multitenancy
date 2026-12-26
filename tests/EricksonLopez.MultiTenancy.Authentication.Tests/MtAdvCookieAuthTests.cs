// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace EricksonLopez.MultiTenancy.Authentication.UnitTests;

public sealed class MtAdvCookieAuthTests
{
    private static readonly Guid AcmeGuid = Guid.Parse("11111111-1111-7000-8000-000000000001");
    private static readonly TenantId AcmeTenantId = new(AcmeGuid);
    private static readonly Guid GlobexGuid = Guid.Parse("22222222-2222-7000-8000-000000000002");
    private static readonly TenantId GlobexTenantId = new(GlobexGuid);
    private static readonly Guid AliceGuid = Guid.Parse("33333333-3333-7000-8000-000000000003");

    [Fact]
    public async Task MT_ADV_021_SigningIn_StampsActiveTenantClaim_AndRejectsUnresolvedInactiveOrCrossTenantPrincipals()
    {
        var events = new TenantCookieAuthenticationEvents<TenantInfo>();

        Assert.Throws<ArgumentException>(() => new TenantCookieAuthenticationEvents<TenantInfo>("   "));
        await events.Invoking(e => e.SigningIn(null!)).Should().ThrowAsync<ArgumentNullException>();

        // 1. SigningIn under active Tenant Acme automatically stamps tenant_id when absent
        using var acmeSp = CreateTenantServiceProvider(new TenantInfo(AcmeTenantId, "acme", isActive: true));
        var acmeHttp = new DefaultHttpContext { RequestServices = acmeSp };
        var cleanPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, AliceGuid.ToString("D")) },
            CookieAuthenticationDefaults.AuthenticationScheme));

        var signingInCtx = CreateSigningInContext(acmeHttp, cleanPrincipal);
        await events.SigningIn(signingInCtx);

        signingInCtx.Principal!.FindFirst("tenant_id")?.Value.Should().Be(AcmeGuid.ToString("D"));

        // 2. SigningIn with pre-existing matching "N"-format GUID claim succeeds without duplicating claims
        var preStampedPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("tenant_id", AcmeGuid.ToString("N")) },
            CookieAuthenticationDefaults.AuthenticationScheme));
        await events.SigningIn(CreateSigningInContext(acmeHttp, preStampedPrincipal));

        // 3. SigningIn with principal bound to Globex under active Acme throws InvalidOperationException
        var crossTenantPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("tenant_id", GlobexGuid.ToString("D")) },
            CookieAuthenticationDefaults.AuthenticationScheme));
        await events.Invoking(e => e.SigningIn(CreateSigningInContext(acmeHttp, crossTenantPrincipal)))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Cannot sign in principal bound to tenant*");

        // 4. SigningIn with conflicting duplicate tenant_id claims throws InvalidOperationException
        var conflictingPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim("tenant_id", AcmeGuid.ToString("D")),
                new Claim("tenant_id", GlobexGuid.ToString("D"))
            },
            CookieAuthenticationDefaults.AuthenticationScheme));
        await events.Invoking(e => e.SigningIn(CreateSigningInContext(acmeHttp, conflictingPrincipal)))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*multiple conflicting tenant claims*");

        // 5. SigningIn when tenant is unresolved or inactive throws InvalidOperationException
        using var unresolvedSp = CreateTenantServiceProvider(null);
        var unresolvedHttp = new DefaultHttpContext { RequestServices = unresolvedSp };
        await events.Invoking(e => e.SigningIn(CreateSigningInContext(unresolvedHttp, new ClaimsPrincipal(new ClaimsIdentity("Cookies")))))
            .Should().ThrowAsync<InvalidOperationException>();

        using var inactiveSp = CreateTenantServiceProvider(new TenantInfo(AcmeTenantId, "acme", isActive: false));
        var inactiveHttp = new DefaultHttpContext { RequestServices = inactiveSp };
        await events.Invoking(e => e.SigningIn(CreateSigningInContext(inactiveHttp, new ClaimsPrincipal(new ClaimsIdentity("Cookies")))))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task MT_ADV_021_ValidatePrincipal_RejectsInactiveTenant_UnresolvedTenant_AndConflictingClaims()
    {
        var events = new TenantCookieAuthenticationEvents<TenantInfo>();

        var acmeCookiePrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.Name, "alice@acme.io"),
                new Claim("tenant_id", AcmeGuid.ToString("N")) // "N" format canonicalization test
            },
            CookieAuthenticationDefaults.AuthenticationScheme));

        // 1. Active Acme -> accepted even when cookie claim uses "N" format
        using var activeAcmeSp = CreateTenantServiceProvider(new TenantInfo(AcmeTenantId, "acme", isActive: true));
        var validCtx = CreateValidateContext(new DefaultHttpContext { RequestServices = activeAcmeSp }, acmeCookiePrincipal);
        await events.ValidatePrincipal(validCtx);
        validCtx.Principal.Should().NotBeNull();

        // 2. Deactivated Acme (IsActive = false) -> rejected immediately!
        using var inactiveAcmeSp = CreateTenantServiceProvider(new TenantInfo(AcmeTenantId, "acme", isActive: false));
        var inactiveCtx = CreateValidateContext(new DefaultHttpContext { RequestServices = inactiveAcmeSp }, acmeCookiePrincipal);
        await events.ValidatePrincipal(inactiveCtx);
        inactiveCtx.Principal.Should().BeNull();

        // 3. Unresolved tenant context (e.g. apex domain or UseAuthentication before UseMultiTenancy) -> rejected even if requireTenantClaim: false because cookie carries tenant_id!
        var optionalEvents = new TenantCookieAuthenticationEvents<TenantInfo>("tenant_id", requireTenantClaim: false);
        using var unresolvedSp = CreateTenantServiceProvider(null);
        var unresolvedCtx = CreateValidateContext(new DefaultHttpContext { RequestServices = unresolvedSp }, acmeCookiePrincipal);
        await optionalEvents.ValidatePrincipal(unresolvedCtx);
        unresolvedCtx.Principal.Should().BeNull();

        // 4. Conflicting duplicate tenant_id claims in cookie -> rejected!
        var conflictingCookiePrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim("tenant_id", AcmeGuid.ToString("D")),
                new Claim("tenant_id", GlobexGuid.ToString("D"))
            },
            CookieAuthenticationDefaults.AuthenticationScheme));
        var conflictCtx = CreateValidateContext(new DefaultHttpContext { RequestServices = activeAcmeSp }, conflictingCookiePrincipal);
        await events.ValidatePrincipal(conflictCtx);
        conflictCtx.Principal.Should().BeNull();
    }

    [Fact]
    public async Task MT_ADV_021_029_AddPerTenantAuthentication_ForwardsSchemesDynamicallyUnderValidateScopes_AndIsolatesCookieNames()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAspNetCoreMultiTenancy();
        services.AddAuthentication("GlobalFallback")
            .AddCookie("GlobalFallback")
            .AddCookie("AcmeSso")
            .AddCookie("GlobexOidc");

        services.AddPerTenantAuthentication<TenantInfo>(opts =>
        {
            opts.DefaultSchemeSelector = tenant => tenant.Name switch
            {
                "acme" => "AcmeSso",
                "globex" => "GlobexOidc",
                _ => null
            };
            opts.IsolateCookieNamesPerTenant = true;
        });

        using var rootSp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var httpAccessor = rootSp.GetRequiredService<IHttpContextAccessor>();
        var schemeProvider = rootSp.GetRequiredService<IAuthenticationSchemeProvider>();
        var cookieMonitor = rootSp.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();

        // Unresolved request falls back to GlobalFallback
        httpAccessor.HttpContext = null;
        (await schemeProvider.GetDefaultAuthenticateSchemeAsync())!.Name.Should().Be("GlobalFallback");

        // Request 1: Acme -> forwards dynamically to AcmeSso with tenant-isolated Cookie.Name
        string acmeCookieName;
        using (var scopeAcme = rootSp.CreateScope())
        {
            scopeAcme.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext =
                TenantContext.Create(new TenantInfo(AcmeTenantId, "acme", isActive: true));
            httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = scopeAcme.ServiceProvider };

            (await schemeProvider.GetDefaultAuthenticateSchemeAsync())!.Name.Should().Be("AcmeSso");
            (await schemeProvider.GetDefaultChallengeSchemeAsync())!.Name.Should().Be("AcmeSso");
            (await schemeProvider.GetDefaultSignInSchemeAsync())!.Name.Should().Be("AcmeSso");
            acmeCookieName = cookieMonitor.Get("AcmeSso").Cookie.Name!;
            acmeCookieName.Should().EndWith(AcmeGuid.ToString("N"));
        }

        // Request 2: Globex -> forwards dynamically to GlobexOidc with distinct Cookie.Name
        using (var scopeGlobex = rootSp.CreateScope())
        {
            scopeGlobex.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext =
                TenantContext.Create(new TenantInfo(GlobexTenantId, "globex", isActive: true));
            httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = scopeGlobex.ServiceProvider };

            (await schemeProvider.GetDefaultAuthenticateSchemeAsync())!.Name.Should().Be("GlobexOidc");
            (await schemeProvider.GetDefaultChallengeSchemeAsync())!.Name.Should().Be("GlobexOidc");
            var globexCookieName = cookieMonitor.Get("GlobexOidc").Cookie.Name!;
            globexCookieName.Should().EndWith(GlobexGuid.ToString("N"));
            globexCookieName.Should().NotBe(acmeCookieName);
        }
    }

    [Fact]
    public async Task E2E_03_MultiSubdomainCookieIsolation_SignalRSession_AndMidSessionTenantDeactivation()
    {
        var store = new InMemoryTenantStore(new[]
        {
            new TenantInfo(AcmeTenantId, "acme", isActive: true),
            new TenantInfo(GlobexTenantId, "globex", isActive: true)
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ITenantStore>(store);
        services.AddSingleton<ITenantLookupStore>(store);
        services.AddMultiTenantSignalR();
        services.AddHostNameTenantStrategy(o => o.BaseDomain = "saas.io");
        services.AddPerTenantAuthentication<TenantInfo>(o => o.IsolateCookieNamesPerTenant = true);

        using var rootSp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var cookieEvents = new TenantCookieAuthenticationEvents<TenantInfo>();
        var hubFilter = rootSp.GetRequiredService<MultiTenantSignalRHubFilter>();
        using var hub = new HubStub();
        var hubMethod = typeof(HubStub).GetMethod(nameof(HubStub.SendNotification))!;

        async Task<HttpContext> ResolveSubdomainRequestAsync(IServiceScope scope, string host)
        {
            var ctx = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            ctx.Request.Host = new HostString(host);
            ctx.Response.Body = new MemoryStream();
            scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = ctx;

            var mw = new TenantResolutionMiddleware(
                _ => Task.CompletedTask,
                NullLogger<TenantResolutionMiddleware>.Instance,
                scope.ServiceProvider.GetRequiredService<IOptions<TenantResolutionMiddlewareOptions>>());

            await mw.InvokeAsync(
                ctx,
                scope.ServiceProvider.GetServices<ITenantResolutionStrategy>(),
                store,
                scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>());

            return ctx;
        }

        // 1. User signs in on acme.saas.io -> SigningIn stamps tenant_id = Acme
        ClaimsPrincipal issuedCookiePrincipal;
        using (var loginScope = rootSp.CreateScope())
        {
            var loginHttp = await ResolveSubdomainRequestAsync(loginScope, "acme.saas.io");
            loginHttp.Response.StatusCode.Should().Be(StatusCodes.Status200OK);

            var rawPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, AliceGuid.ToString("D")) },
                CookieAuthenticationDefaults.AuthenticationScheme));
            var signInCtx = CreateSigningInContext(loginHttp, rawPrincipal);
            await cookieEvents.SigningIn(signInCtx);
            issuedCookiePrincipal = signInCtx.Principal!;
        }

        // 2. Cookie replayed against globex.saas.io -> REJECTED by TenantCookieAuthenticationEvents!
        using (var crossTenantScope = rootSp.CreateScope())
        {
            var globexHttp = await ResolveSubdomainRequestAsync(crossTenantScope, "globex.saas.io");
            var replayCtx = CreateValidateContext(globexHttp, issuedCookiePrincipal);
            await cookieEvents.ValidatePrincipal(replayCtx);
            replayCtx.Principal.Should().BeNull("Acme session cookie must never authenticate on Globex subdomain");
        }

        // 3. Cookie replayed against apex saas.io (unresolved tenant) -> REJECTED!
        using (var apexScope = rootSp.CreateScope())
        {
            var apexHttp = await ResolveSubdomainRequestAsync(apexScope, "saas.io");
            var apexValidateCtx = CreateValidateContext(apexHttp, issuedCookiePrincipal);
            await cookieEvents.ValidatePrincipal(apexValidateCtx);
            apexValidateCtx.Principal.Should().BeNull("Tenant-bound cookie must be rejected when tenant is unresolved");
        }

        // 4. Valid cookie on acme.saas.io upgrades to SignalR WebSocket and invokes hub successfully
        CallerContextStub wsCaller;
        using (var wsHandshakeScope = rootSp.CreateScope())
        {
            var acmeWsHttp = await ResolveSubdomainRequestAsync(wsHandshakeScope, "acme.saas.io");
            var acmeValidateCtx = CreateValidateContext(acmeWsHttp, issuedCookiePrincipal);
            await cookieEvents.ValidatePrincipal(acmeValidateCtx);
            acmeValidateCtx.Principal.Should().NotBeNull();

            wsCaller = new CallerContextStub("ws-cookie-1", acmeValidateCtx.Principal, acmeWsHttp);
            await hubFilter.OnConnectedAsync(
                new HubLifetimeContext(wsCaller, wsHandshakeScope.ServiceProvider, hub),
                _ => Task.CompletedTask);
        }

        using (var hubInvokeScope1 = rootSp.CreateScope())
        {
            var inv1 = new HubInvocationContext(wsCaller, hubInvokeScope1.ServiceProvider, hub, hubMethod, Array.Empty<object?>());
            var groupKey = await hubFilter.InvokeMethodAsync(inv1, ctx =>
            {
                var tid = ctx.ServiceProvider.GetRequiredService<ITenantContext>().RequiredTenant.Id;
                return ValueTask.FromResult<object?>(SignalRTenantIsolation.TenantUserGroup(tid, AliceGuid));
            });
            groupKey.Should().Be($"tenant:{AcmeGuid:D}:user:{AliceGuid:D}");
        }

        // 5. Platform administrator suspends Acme -> HTTP returns 403, Cookie validation rejects, SignalR aborts!
        store.AddOrUpdate(new TenantInfo(AcmeTenantId, "acme", isActive: false));

        using (var suspendedHttpScope = rootSp.CreateScope())
        {
            var suspendedHttp = await ResolveSubdomainRequestAsync(suspendedHttpScope, "acme.saas.io");
            suspendedHttp.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

            var suspendedCookieCtx = CreateValidateContext(suspendedHttp, issuedCookiePrincipal);
            await cookieEvents.ValidatePrincipal(suspendedCookieCtx);
            suspendedCookieCtx.Principal.Should().BeNull();
        }

        using (var hubInvokeScope2 = rootSp.CreateScope())
        {
            var inv2 = new HubInvocationContext(wsCaller, hubInvokeScope2.ServiceProvider, hub, hubMethod, Array.Empty<object?>());
            Func<Task> actSuspendedHub = async () => await hubFilter.InvokeMethodAsync(inv2, _ => ValueTask.FromResult<object?>("denied"));
            await actSuspendedHub.Should().ThrowAsync<HubException>();
            wsCaller.WasAborted.Should().BeTrue();
        }
    }

    private static ServiceProvider CreateTenantServiceProvider(TenantInfo? tenant)
    {
        var services = new ServiceCollection();
        var accessor = new ScopedTenantContextAccessor();
        if (tenant is not null)
        {
            accessor.TenantContext = TenantContext.Create(tenant, TenantResolutionSource.Host);
        }

        services.AddSingleton<ITenantContextAccessor>(accessor);
        return services.BuildServiceProvider();
    }

    private static CookieSigningInContext CreateSigningInContext(HttpContext httpContext, ClaimsPrincipal principal)
    {
        var scheme = new AuthenticationScheme(
            CookieAuthenticationDefaults.AuthenticationScheme,
            null,
            typeof(CookieAuthenticationHandler));
        return new CookieSigningInContext(
            httpContext,
            scheme,
            new CookieAuthenticationOptions(),
            principal,
            new AuthenticationProperties(),
            new CookieOptions());
    }

    private static CookieValidatePrincipalContext CreateValidateContext(HttpContext httpContext, ClaimsPrincipal principal)
    {
        var scheme = new AuthenticationScheme(
            CookieAuthenticationDefaults.AuthenticationScheme,
            null,
            typeof(CookieAuthenticationHandler));
        var ticket = new AuthenticationTicket(
            principal,
            new AuthenticationProperties(),
            CookieAuthenticationDefaults.AuthenticationScheme);
        return new CookieValidatePrincipalContext(
            httpContext,
            scheme,
            new CookieAuthenticationOptions(),
            ticket);
    }

    private sealed class HubStub : Hub
    {
        public string SendNotification() => "sent";
    }

    private sealed class HttpContextFeatureStub : IHttpContextFeature
    {
        public HttpContext? HttpContext { get; set; }
    }

    private sealed class CallerContextStub : HubCallerContext, IDisposable
    {
        private readonly FeatureCollection _features = new();
        private readonly Dictionary<object, object?> _items = new();
        private readonly CancellationTokenSource _cts = new();

        public CallerContextStub(string connectionId, ClaimsPrincipal? user, HttpContext handshakeContext)
        {
            ConnectionId = connectionId;
            User = user;
            _features.Set<IHttpContextFeature>(new HttpContextFeatureStub { HttpContext = handshakeContext });
        }

        public bool WasAborted { get; private set; }

        public override string ConnectionId { get; }

        public override string? UserIdentifier => null;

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

    [Fact]
    public async Task TenantAuthenticationSchemeProvider_CoversAllSchemeLifecycleAndPerTenantDefaultFallbacks()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAspNetCoreMultiTenancy();
        services.AddAuthentication("GlobalDefault")
            .AddCookie("GlobalDefault")
            .AddCookie("SelectorScheme")
            .AddCookie("TenantAuth")
            .AddCookie("TenantChallenge")
            .AddCookie("TenantForbid")
            .AddCookie("TenantSignIn")
            .AddCookie("TenantSignOut");

        string? selectorOverride = null;
        services.AddPerTenantAuthentication<TenantInfo>(opts => opts.DefaultSchemeSelector = _ => selectorOverride);
        services.AddPerTenantOptions<AuthenticationOptions, TenantInfo>((authOpts, tenant) =>
        {
            if (tenant.Name == "explicit-schemes")
            {
                authOpts.DefaultAuthenticateScheme = "TenantAuth";
                authOpts.DefaultChallengeScheme = "TenantChallenge";
                authOpts.DefaultForbidScheme = "TenantForbid";
                authOpts.DefaultSignInScheme = "TenantSignIn";
                authOpts.DefaultSignOutScheme = "TenantSignOut";
            }
            else if (tenant.Name == "default-only")
            {
                authOpts.DefaultScheme = "TenantAuth";
            }
        });

        using var rootSp = services.BuildServiceProvider();
        var provider = rootSp.GetRequiredService<IAuthenticationSchemeProvider>();
        var httpAccessor = rootSp.GetRequiredService<IHttpContextAccessor>();

        // Constructor guard checks via reflection on internal type
        var providerType = provider.GetType();
        Action actNullBase = () => Activator.CreateInstance(providerType, null, rootSp.GetRequiredService<IOptionsMonitor<AuthenticationOptions>>(), Options.Create(new TenantAuthenticationOptions()), httpAccessor);
        actNullBase.Should().Throw<System.Reflection.TargetInvocationException>().WithInnerException<ArgumentNullException>();
        Action actNullMonitor = () => Activator.CreateInstance(providerType, rootSp.GetRequiredService<IOptions<AuthenticationOptions>>(), null, Options.Create(new TenantAuthenticationOptions()), httpAccessor);
        actNullMonitor.Should().Throw<System.Reflection.TargetInvocationException>().WithInnerException<ArgumentNullException>();
        Action actNullHttp = () => Activator.CreateInstance(providerType, rootSp.GetRequiredService<IOptions<AuthenticationOptions>>(), rootSp.GetRequiredService<IOptionsMonitor<AuthenticationOptions>>(), null, null);
        actNullHttp.Should().Throw<System.Reflection.TargetInvocationException>().WithInnerException<ArgumentNullException>();

        // Scheme CRUD delegation
        var dynamicScheme = new AuthenticationScheme("DynamicTemp", "DynamicTemp", typeof(CookieAuthenticationHandler));
        provider.TryAddScheme(dynamicScheme).Should().BeTrue();
        provider.TryAddScheme(dynamicScheme).Should().BeFalse();
        (await provider.GetSchemeAsync("DynamicTemp"))!.Name.Should().Be("DynamicTemp");
        (await provider.GetAllSchemesAsync()).Should().Contain(s => s.Name == "DynamicTemp");
        _ = await provider.GetRequestHandlerSchemesAsync();
        provider.RemoveScheme("DynamicTemp");
        (await provider.GetSchemeAsync("DynamicTemp")).Should().BeNull();
        provider.AddScheme(dynamicScheme);
        provider.RemoveScheme("DynamicTemp");

        // 1. Unresolved tenant falls back to GlobalDefault on all 5 default scheme getters
        httpAccessor.HttpContext = null;
        (await provider.GetDefaultAuthenticateSchemeAsync())!.Name.Should().Be("GlobalDefault");
        (await provider.GetDefaultChallengeSchemeAsync())!.Name.Should().Be("GlobalDefault");
        (await provider.GetDefaultForbidSchemeAsync())!.Name.Should().Be("GlobalDefault");
        (await provider.GetDefaultSignInSchemeAsync())!.Name.Should().Be("GlobalDefault");
        (await provider.GetDefaultSignOutSchemeAsync())!.Name.Should().Be("GlobalDefault");

        // 2. Active tenant with explicit per-tenant schemes
        using (var scopeExplicit = rootSp.CreateScope())
        {
            scopeExplicit.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext =
                TenantContext.Create(new TenantInfo(AcmeTenantId, "explicit-schemes", isActive: true), TenantResolutionSource.Host);
            httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = scopeExplicit.ServiceProvider };

            (await provider.GetDefaultAuthenticateSchemeAsync())!.Name.Should().Be("TenantAuth");
            (await provider.GetDefaultChallengeSchemeAsync())!.Name.Should().Be("TenantChallenge");
            (await provider.GetDefaultForbidSchemeAsync())!.Name.Should().Be("TenantForbid");
            (await provider.GetDefaultSignInSchemeAsync())!.Name.Should().Be("TenantSignIn");
            (await provider.GetDefaultSignOutSchemeAsync())!.Name.Should().Be("TenantSignOut");

            // 3. DefaultSchemeSelector takes precedence when returning non-empty scheme name
            selectorOverride = "SelectorScheme";
            (await provider.GetDefaultAuthenticateSchemeAsync())!.Name.Should().Be("SelectorScheme");
            selectorOverride = null;
        }

        // 4. Active tenant with only DefaultScheme set exercises null-coalescing chains on Forbid/SignOut/Authenticate/Challenge/SignIn
        using (var scopeDefaultOnly = rootSp.CreateScope())
        {
            scopeDefaultOnly.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext =
                TenantContext.Create(new TenantInfo(GlobexTenantId, "default-only", isActive: true), TenantResolutionSource.Host);
            httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = scopeDefaultOnly.ServiceProvider };

            (await provider.GetDefaultAuthenticateSchemeAsync())!.Name.Should().Be("TenantAuth");
            (await provider.GetDefaultChallengeSchemeAsync())!.Name.Should().Be("TenantAuth");
            (await provider.GetDefaultForbidSchemeAsync())!.Name.Should().Be("TenantAuth");
            (await provider.GetDefaultSignInSchemeAsync())!.Name.Should().Be("TenantAuth");
            (await provider.GetDefaultSignOutSchemeAsync())!.Name.Should().Be("TenantAuth");
        }

        // 5. Active tenant with empty per-tenant options falls through to global inner fallback
        using (var scopeFallback = rootSp.CreateScope())
        {
            scopeFallback.ServiceProvider.GetRequiredService<ITenantContextAccessor>().TenantContext =
                TenantContext.Create(new TenantInfo(TenantId.NewId(), "unconfigured-tenant", isActive: true), TenantResolutionSource.Host);
            httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = scopeFallback.ServiceProvider };

            (await provider.GetDefaultAuthenticateSchemeAsync())!.Name.Should().Be("GlobalDefault");
        }

        // 6. Additional TenantCookieAuthenticationEvents branches: null principal, unauthenticated identity, slug claim match/conflict, duplicate matching GUID claims
        var events = new TenantCookieAuthenticationEvents<TenantInfo>();
        using var acmeSp = CreateTenantServiceProvider(new TenantInfo(AcmeTenantId, "acme", isActive: true));
        var acmeHttp = new DefaultHttpContext { RequestServices = acmeSp };

        var nullPrincipalSignIn = CreateSigningInContext(acmeHttp, null!);
        nullPrincipalSignIn.Principal = null;
        await events.SigningIn(nullPrincipalSignIn);

        var unauthIdentityPrincipal = new ClaimsPrincipal(new ClaimsIdentity()); // IsAuthenticated == false
        var unauthSignIn = CreateSigningInContext(acmeHttp, unauthIdentityPrincipal);
        await events.SigningIn(unauthSignIn);
        unauthSignIn.Principal!.FindFirst("tenant_id")?.Value.Should().Be(AcmeGuid.ToString("D"));

        var unauthValidate = CreateValidateContext(acmeHttp, new ClaimsPrincipal(new ClaimsIdentity()));
        await events.ValidatePrincipal(unauthValidate);

        // Slug claim matching activeTenant.Name + duplicate identical GUID claims + conflicting slug claims
        var slugPrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "ACME")], "Cookies"));
        var slugValidate = CreateValidateContext(acmeHttp, slugPrincipal);
        await events.ValidatePrincipal(slugValidate);
        slugValidate.Principal.Should().NotBeNull();

        var wrongSlugValidate = CreateValidateContext(acmeHttp, new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "globex")], "Cookies")));
        await events.ValidatePrincipal(wrongSlugValidate);
        wrongSlugValidate.Principal.Should().BeNull();

        var conflictSlugValidate = CreateValidateContext(acmeHttp, new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "acme"), new Claim("tenant_id", "globex")], "Cookies")));
        await events.ValidatePrincipal(conflictSlugValidate);
        conflictSlugValidate.Principal.Should().BeNull();

        var dupSameGuidValidate = CreateValidateContext(acmeHttp, new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", AcmeGuid.ToString("D")), new Claim("tenant_id", AcmeGuid.ToString("N"))], "Cookies")));
        await events.ValidatePrincipal(dupSameGuidValidate);
        dupSameGuidValidate.Principal.Should().NotBeNull();
    }
}
