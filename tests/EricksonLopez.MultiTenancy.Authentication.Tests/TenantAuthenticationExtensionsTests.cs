// Copyright © Erickson Lopez. MIT License.
using System;
using System.Linq;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.Authentication.UnitTests;

public class TenantAuthenticationExtensionsTests
{
    private class DummyOptions { }

    [Fact]
    public void AddPerTenantAuthentication_NullServices_ThrowsArgumentNullException()
    {
        IServiceCollection services = null!;
        var act = () => services.AddPerTenantAuthentication<TenantInfo>();
        act.Should().Throw<ArgumentNullException>().WithParameterName("services");
    }

    [Fact]
    public void AddPerTenantAuthentication_RegistersCoreAndCookieCaches_AndReturnsServices()
    {
        var services = new ServiceCollection();
        services.AddOptions();

        var returnedServices = services.AddPerTenantAuthentication<TenantInfo>();
        returnedServices.Should().BeSameAs(services);

        var authCache = services.FirstOrDefault(d => d.ServiceType == typeof(IOptionsMonitorCache<AuthenticationOptions>));
        authCache.Should().NotBeNull();
        authCache!.ImplementationType.Should().Be<TenantOptionsCache<AuthenticationOptions, TenantInfo>>();

        var cookieCache = services.FirstOrDefault(d => d.ServiceType == typeof(IOptionsMonitorCache<CookieAuthenticationOptions>));
        cookieCache.Should().NotBeNull();
        cookieCache!.ImplementationType.Should().Be<TenantOptionsCache<CookieAuthenticationOptions, TenantInfo>>();
    }

    [Fact]
    public void AddPerTenantAuthentication_WithOptions_NullServices_ThrowsArgumentNullException()
    {
        IServiceCollection services = null!;
        var act = () => services.AddPerTenantAuthentication<TenantInfo>(_ => { });
        act.Should().Throw<ArgumentNullException>().WithParameterName("services");
    }

    [Fact]
    public void AddPerTenantAuthentication_WithOptions_NullConfigure_ThrowsArgumentNullException()
    {
        var services = new ServiceCollection();
        var act = () => services.AddPerTenantAuthentication<TenantInfo>(null!);
        act.Should().Throw<ArgumentNullException>().WithParameterName("configure");
    }

    [Fact]
    public void AddPerTenantAuthentication_WithOptions_RegistersServicesAndConfiguresOptions()
    {
        var services = new ServiceCollection();
        services.AddOptions();

        var returnedServices = services.AddPerTenantAuthentication<TenantInfo>(options =>
        {
            options.DefaultSchemeSelector = tenant => tenant.Name == "Acme" ? "AcmeScheme" : "DefaultBearer";
        });

        returnedServices.Should().BeSameAs(services);

        var authCache = services.FirstOrDefault(d => d.ServiceType == typeof(IOptionsMonitorCache<AuthenticationOptions>));
        authCache.Should().NotBeNull();

        var cookieCache = services.FirstOrDefault(d => d.ServiceType == typeof(IOptionsMonitorCache<CookieAuthenticationOptions>));
        cookieCache.Should().NotBeNull();

        using var sp = services.BuildServiceProvider();
        var opt = sp.GetRequiredService<IOptions<TenantAuthenticationOptions>>().Value;
        opt.DefaultSchemeSelector.Should().NotBeNull();
    }

    [Fact]
    public void AddPerTenantAuthentication_WithOptions_NullSelector_FallsBackToDefaultRegistration()
    {
        var services = new ServiceCollection();
        services.AddOptions();

        var returnedServices = services.AddPerTenantAuthentication<TenantInfo>(options =>
        {
            options.DefaultSchemeSelector = null;
        });

        returnedServices.Should().BeSameAs(services);

        var authCache = services.FirstOrDefault(d => d.ServiceType == typeof(IOptionsMonitorCache<AuthenticationOptions>));
        authCache.Should().NotBeNull();
    }

    [Fact]
    public void AddPerTenantAuthentication_WithOptions_ExecutesSchemeSelector_SetsDefaultScheme_WhenNonNull()
    {
        var services = new ServiceCollection();
        services.AddOptions();

        var tenant = new TenantInfo(TenantId.NewId(), "Acme");
        var context = Substitute.For<ITenantContext>();
        context.Tenant.Returns(tenant);

        var accessor = Substitute.For<ITenantContextAccessor>();
        accessor.TenantContext.Returns(context);
        services.AddSingleton(accessor);

        services.AddPerTenantAuthentication<TenantInfo>(options =>
        {
            options.DefaultSchemeSelector = t => t.Name == "Acme" ? "AcmeScheme" : "FallbackScheme";
        });

        using var sp = services.BuildServiceProvider();
        var configure = sp.GetRequiredService<IConfigureOptions<AuthenticationOptions>>();
        var authOptions = new AuthenticationOptions();
        configure.Configure(authOptions);

        authOptions.DefaultScheme.Should().Be("AcmeScheme");
    }

    [Fact]
    public void AddPerTenantAuthentication_WithOptions_ExecutesSchemeSelector_LeavesDefaultScheme_WhenNullOrEmpty()
    {
        var services = new ServiceCollection();
        services.AddOptions();

        var tenant = new TenantInfo(TenantId.NewId(), "Other");
        var context = Substitute.For<ITenantContext>();
        context.Tenant.Returns(tenant);

        var accessor = Substitute.For<ITenantContextAccessor>();
        accessor.TenantContext.Returns(context);
        services.AddSingleton(accessor);

        services.AddPerTenantAuthentication<TenantInfo>(options =>
        {
            options.DefaultSchemeSelector = _ => string.Empty;
        });

        using var sp = services.BuildServiceProvider();
        var configure = sp.GetRequiredService<IConfigureOptions<AuthenticationOptions>>();
        var authOptions = new AuthenticationOptions();
        configure.Configure(authOptions);

        authOptions.DefaultScheme.Should().BeNull();
    }

    [Fact]
    public async System.Threading.Tasks.Task TenantAuthenticationSchemeProvider_ForbidSignOutAndSelectorBranches_ResolvePerTenantAndFallback()
    {
        var tenantId = TenantId.NewId();
        var tenant = new TenantInfo(tenantId, "acme");

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication()
            .AddCookie("SchemeA")
            .AddCookie("SchemeB");
        services.AddPerTenantAuthentication<TenantInfo>(opts =>
        {
            opts.DefaultSchemeSelector = t => t.Name == "selector-hit" ? "SchemeB" : null;
        });
        services.AddPerTenantOptions<AuthenticationOptions, TenantInfo>((opts, _) =>
        {
            opts.DefaultScheme = "SchemeA";
        });

        using var sp = services.BuildServiceProvider();
        var provider = sp.GetRequiredService<IAuthenticationSchemeProvider>();

        // 1. No HttpContext and no AmbientTenantContextHolder -> falls back to inner provider
        (await provider.GetDefaultForbidSchemeAsync()).Should().BeNull();
        (await provider.GetDefaultSignOutSchemeAsync()).Should().BeNull();

        // 2. Active tenant via AmbientTenantContextHolder (HttpContext == null) -> DefaultScheme fallback on Forbid & SignOut
        using (AmbientTenantContextHolder.SetCurrentScoped(new TenantContext<TenantInfo>(tenant, TenantResolutionSource.ExplicitScope)))
        {
            (await provider.GetDefaultForbidSchemeAsync())!.Name.Should().Be("SchemeA");
            (await provider.GetDefaultSignOutSchemeAsync())!.Name.Should().Be("SchemeA");
        }

        // 3. DefaultSchemeSelector returning non-empty scheme name
        var selectorTenant = new TenantInfo(TenantId.NewId(), "selector-hit");
        using (AmbientTenantContextHolder.SetCurrentScoped(new TenantContext<TenantInfo>(selectorTenant, TenantResolutionSource.ExplicitScope)))
        {
            (await provider.GetDefaultAuthenticateSchemeAsync())!.Name.Should().Be("SchemeB");
        }
    }
}
