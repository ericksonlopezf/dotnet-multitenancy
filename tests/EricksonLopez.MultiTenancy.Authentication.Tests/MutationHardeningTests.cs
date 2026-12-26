// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EricksonLopez.MultiTenancy.Authentication.UnitTests;

public sealed class MutationHardeningTests
{
    [Fact]
    public async Task Extensions_SchemeProvider_And_CookieEvents_PrecedenceFormattingAndClaims_KillAllMutants()
    {
        var tidA = TenantId.NewId();
        var tidB = TenantId.NewId();
        var tenantA = new TenantInfo(tidA, "acme");
        var tenantB = new TenantInfo(tidB, "globex");

        // 1. AddPerTenantAuthentication null guards & IsolateCookieNamesPerTenant formatting (null/whitespace vs custom base name)
        Action nullConfigure = () => new ServiceCollection().AddPerTenantAuthentication<TenantInfo>(null!);
        nullConfigure.Should().Throw<ArgumentNullException>().WithParameterName("configure");

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication()
            .AddCookie("CookieDefault")
            .AddCookie("ChallScheme")
            .AddCookie("ForbidScheme")
            .AddCookie("SignInScheme")
            .AddCookie("SignOutScheme");
        services.AddPerTenantAuthentication<TenantInfo>(opts =>
        {
            opts.IsolateCookieNamesPerTenant = true;
        });

        using (var sp = services.BuildServiceProvider())
        using (AmbientTenantContextHolder.SetCurrentScoped(new TenantContext<TenantInfo>(tenantA, TenantResolutionSource.ExplicitScope)))
        {
            var configures = sp.GetServices<IConfigureOptions<CookieAuthenticationOptions>>();
            var blankCookieOpts = new CookieAuthenticationOptions();
            blankCookieOpts.Cookie.Name = "   ";
            foreach (var c in configures) { c.Configure(blankCookieOpts); }
            blankCookieOpts.Cookie.Name.Should().Be($".AspNetCore.Cookies.{tidA.Value:N}");

            var customCookieOpts = new CookieAuthenticationOptions();
            customCookieOpts.Cookie.Name = ".CustomAuth";
            foreach (var c in configures) { c.Configure(customCookieOpts); }
            customCookieOpts.Cookie.Name.Should().Be($".CustomAuth.{tidA.Value:N}");
        }

        // 2. TenantAuthenticationSchemeProvider null-coalescing precedence (Forbid > Challenge > Default; SignOut > SignIn > Default)
        //    AND HttpContext accessor precedence over AmbientTenantContextHolder!
        var schemeServices = new ServiceCollection();
        schemeServices.AddLogging();
        var httpAccessor = new HttpContextAccessor();
        schemeServices.AddSingleton<IHttpContextAccessor>(httpAccessor);
        schemeServices.AddAuthentication()
            .AddCookie("S_Default")
            .AddCookie("S_Challenge")
            .AddCookie("S_Forbid")
            .AddCookie("S_SignIn")
            .AddCookie("S_SignOut");
        schemeServices.AddPerTenantAuthentication<TenantInfo>();
        schemeServices.AddPerTenantOptions<AuthenticationOptions, TenantInfo>((opts, t) =>
        {
            if (t.Id == tidA)
            {
                opts.DefaultScheme = "S_Default";
                opts.DefaultChallengeScheme = "S_Challenge";
                opts.DefaultForbidScheme = "S_Forbid";
                opts.DefaultSignInScheme = "S_SignIn";
                opts.DefaultSignOutScheme = "S_SignOut";
            }
            else
            {
                opts.DefaultScheme = "S_Default";
                opts.DefaultChallengeScheme = "S_Challenge";
                opts.DefaultSignInScheme = "S_SignIn";
            }
        });

        using (var sp = schemeServices.BuildServiceProvider())
        {
            var provider = sp.GetRequiredService<IAuthenticationSchemeProvider>();

            // HttpContext holds TenantA while Ambient holds TenantB -> HttpContext MUST win!
            var reqServices = new ServiceCollection()
                .AddSingleton<ITenantContextAccessor>(new ScopedTenantContextAccessor { TenantContext = new TenantContext<TenantInfo>(tenantA, TenantResolutionSource.JwtClaim) })
                .BuildServiceProvider();
            httpAccessor.HttpContext = new DefaultHttpContext { RequestServices = reqServices };

            using (AmbientTenantContextHolder.SetCurrentScoped(new TenantContext<TenantInfo>(tenantB, TenantResolutionSource.ExplicitScope)))
            {
                (await provider.GetDefaultForbidSchemeAsync())!.Name.Should().Be("S_Forbid");
                (await provider.GetDefaultSignOutSchemeAsync())!.Name.Should().Be("S_SignOut");
            }

            // Fallback to Ambient (TenantB: Forbid=null -> Challenge wins over Default; SignOut=null -> SignIn wins over Default)
            httpAccessor.HttpContext = null;
            using (AmbientTenantContextHolder.SetCurrentScoped(new TenantContext<TenantInfo>(tenantB, TenantResolutionSource.ExplicitScope)))
            {
                (await provider.GetDefaultForbidSchemeAsync())!.Name.Should().Be("S_Challenge");
                (await provider.GetDefaultSignOutSchemeAsync())!.Name.Should().Be("S_SignIn");
            }
        }

        // 3. TenantCookieAuthenticationEvents constructor message, SigningIn identity precedence & format, ValidatePrincipal HttpContext > Ambient, duplicate consistent vs conflicting claims
        ((Action)(() => _ = new TenantCookieAuthenticationEvents<TenantInfo>("   ")))
            .Should().Throw<ArgumentException>()
            .WithMessage("*Tenant claim type cannot be empty or whitespace*");

        var events = new TenantCookieAuthenticationEvents<TenantInfo>("tenant_id", requireTenantClaim: true);
        var scheme = new AuthenticationScheme("Cookies", "Cookies", typeof(CookieAuthenticationHandler));
        var cookieOpts = new CookieAuthenticationOptions();

        // SigningIn when unresolved throws exact message
        var unresolvedHttp = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        var unresolvedSignIn = new CookieSigningInContext(
            unresolvedHttp,
            scheme,
            cookieOpts,
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "u1")], "Cookies")),
            new AuthenticationProperties(),
            (CookieOptions)cookieOpts.CookieManager);
        (await ((Func<Task>)(() => events.SigningIn(unresolvedSignIn))).Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*Cannot issue a tenant-bound authentication cookie when no active tenant context is resolved*");

        // SigningIn with 1st identity unauthenticated and 2nd identity authenticated stamps 2nd identity (NOT 1st!) with D-format GUID
        var tenantAReqSp = new ServiceCollection()
            .AddSingleton<ITenantContextAccessor>(new ScopedTenantContextAccessor { TenantContext = new TenantContext<TenantInfo>(tenantA, TenantResolutionSource.Host) })
            .BuildServiceProvider();
        var tenantAHttp = new DefaultHttpContext { RequestServices = tenantAReqSp };

        var unauthId = new ClaimsIdentity();
        var authId = new ClaimsIdentity([new Claim("sub", "u1")], "Cookies");
        var multiIdPrincipal = new ClaimsPrincipal([unauthId, authId]);
        var signInMulti = new CookieSigningInContext(tenantAHttp, scheme, cookieOpts, multiIdPrincipal, new AuthenticationProperties(), (CookieOptions)cookieOpts.CookieManager);
        await events.SigningIn(signInMulti);
        unauthId.FindFirst("tenant_id").Should().BeNull();
        authId.FindFirst("tenant_id")!.Value.Should().Be(tidA.ToString());

        // SigningIn fallback when single ClaimsIdentity is unauthenticated
        var singleUnauth = new ClaimsIdentity();
        var signInSingleUnauth = new CookieSigningInContext(tenantAHttp, scheme, cookieOpts, new ClaimsPrincipal(singleUnauth), new AuthenticationProperties(), (CookieOptions)cookieOpts.CookieManager);
        await events.SigningIn(signInSingleUnauth);
        singleUnauth.FindFirst("tenant_id")!.Value.Should().Be(tidA.ToString());

        // ValidatePrincipal: HttpContext (TenantA) takes precedence over Ambient (TenantB)
        using (AmbientTenantContextHolder.SetCurrentScoped(new TenantContext<TenantInfo>(tenantB, TenantResolutionSource.ExplicitScope)))
        {
            var ticketA = new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "   "), new Claim("tenant_id", tidA.Value.ToString("D")), new Claim("tenant_id", tidA.Value.ToString("N"))], "Cookies")),
                "Cookies");
            var valCtx = new CookieValidatePrincipalContext(tenantAHttp, scheme, cookieOpts, ticketA);
            await events.ValidatePrincipal(valCtx);
            valCtx.Principal.Should().NotBeNull("HttpContext TenantA must override Ambient TenantB and accept consistent D+N claims");
        }

        // Consistent duplicate slug claims ("acme" and "ACME") succeed, whereas conflicting slug + GUID fails closed
        var slugTicketOk = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "acme"), new Claim("tenant_id", "ACME")], "Cookies")),
            "Cookies");
        var valSlugOk = new CookieValidatePrincipalContext(tenantAHttp, scheme, cookieOpts, slugTicketOk);
        await events.ValidatePrincipal(valSlugOk);
        valSlugOk.Principal.Should().NotBeNull();

        var slugPlusDifferentGuidTicket = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "acme"), new Claim("tenant_id", tidB.ToString())], "Cookies")),
            "Cookies");
        var valConflict = new CookieValidatePrincipalContext(tenantAHttp, scheme, cookieOpts, slugPlusDifferentGuidTicket);
        await events.ValidatePrincipal(valConflict);
        valConflict.Principal.Should().BeNull();
    }
}
