// Copyright © Erickson Lopez. MIT License.
#pragma warning disable CA2012 // ValueTask instances should be awaited (Safe to ignore in NSubstitute configurations)
using System;
using System.IO;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.AspNetCore.Tests;

public sealed class AdversarialMiddlewareSecurityTests
{
    private static readonly Guid TargetGuid = Guid.Parse("99999999-8888-7777-6666-555555555555");
    private static readonly TenantId TargetTenantId = new(TargetGuid);

    [Fact]
    public async Task RequireTenant_True_StrategyYieldsEmptyTenantId_RejectsWith401ProblemDetails()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
        {
            RequireTenant = true
        });

        bool nextCalled = false;
        var middleware = new TenantResolutionMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            NullLogger<TenantResolutionMiddleware>.Instance,
            options);

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        var strategy = Substitute.For<ITenantResolutionStrategy>();
        strategy.ResolveTenantIdAsync(Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(Result<TenantId>.Success(TenantId.Empty)));

        var store = Substitute.For<ITenantStore>();
        var accessor = Substitute.For<ITenantContextAccessor>();

        await middleware.InvokeAsync(context, new[] { strategy }, store, accessor);

        nextCalled.Should().BeFalse("Middleware must never call next when tenant resolves to TenantId.Empty and RequireTenant=true");
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.ContentType.Should().Be("application/problem+json");

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        body.Should().Contain("\"status\":401");
        body.Should().Contain("Tenant context could not be resolved from request and RequireTenant is true.");
    }

    [Fact]
    public async Task RequireTenant_True_NoStrategiesConfigured_RejectsWith401ProblemDetails()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
        {
            RequireTenant = true
        });

        bool nextCalled = false;
        var middleware = new TenantResolutionMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            NullLogger<TenantResolutionMiddleware>.Instance,
            options);

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        var store = Substitute.For<ITenantStore>();
        var accessor = Substitute.For<ITenantContextAccessor>();

        await middleware.InvokeAsync(context, [], store, accessor);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.ContentType.Should().Be("application/problem+json");
    }

    [Fact]
    public async Task RequireTenant_True_AllowAnonymousTenantWithCompositeMetadata_PassesThrough()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
        {
            RequireTenant = true
        });

        bool nextCalled = false;
        var middleware = new TenantResolutionMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            NullLogger<TenantResolutionMiddleware>.Instance,
            options);

        var context = new DefaultHttpContext();
        // Endpoint with multiple metadata items (simulating real ASP.NET Core routing endpoint)
        var endpoint = new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(
                new object(),
                new AllowAnonymousTenantAttribute(),
                new object()),
            "HealthCheckEndpoint");
        context.SetEndpoint(endpoint);

        var store = Substitute.For<ITenantStore>();
        var accessor = Substitute.For<ITenantContextAccessor>();

        await middleware.InvokeAsync(context, [], store, accessor);

        nextCalled.Should().BeTrue("Composite endpoint metadata containing AllowAnonymousTenantAttribute must pass through");
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task RequireTenant_True_TenantResolvedAndFoundInStore_BindsContextAndCallsNext()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
        {
            RequireTenant = true
        });

        bool nextCalled = false;
        var middleware = new TenantResolutionMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            NullLogger<TenantResolutionMiddleware>.Instance,
            options);

        var context = new DefaultHttpContext();

        var strategy = Substitute.For<ITenantResolutionStrategy>();
        strategy.Source.Returns(TenantResolutionSource.Route);
        strategy.ResolveTenantIdAsync(Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(Result<TenantId>.Success(TargetTenantId)));

        var tenantInfo = new TenantInfo(TargetTenantId, "TargetTenant");
        var store = Substitute.For<ITenantStore>();
        store.GetTenantAsync(TargetTenantId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Success(tenantInfo)));

        var accessor = Substitute.For<ITenantContextAccessor>();

        await middleware.InvokeAsync(context, new[] { strategy }, store, accessor);

        nextCalled.Should().BeTrue();
        accessor.Received(1).TenantContext = Arg.Is<ITenantContext>(ctx =>
            ctx.RequiredTenant.Id == TargetTenantId &&
            ctx.Source == TenantResolutionSource.Route);
    }

    [Fact]
    public async Task AntiSpoofing_AuthenticatedUser_TenantClaimMismatch_Returns403Forbidden()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
        {
            ValidateAuthenticatedPrincipalTenantClaim = true
        });

        bool nextCalled = false;
        var middleware = new TenantResolutionMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            NullLogger<TenantResolutionMiddleware>.Instance,
            options);

        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("tenant_id", "11111111-1111-1111-1111-111111111111")
        }, "AuthenticationType"));

        var context = new DefaultHttpContext { User = user };
        context.Response.Body = new MemoryStream();

        var strategy = Substitute.For<ITenantResolutionStrategy>();
        strategy.ResolveTenantIdAsync(Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(Result<TenantId>.Success(TargetTenantId)));

        var store = Substitute.For<ITenantStore>();
        var accessor = Substitute.For<ITenantContextAccessor>();

        await middleware.InvokeAsync(context, new[] { strategy }, store, accessor);

        nextCalled.Should().BeFalse("Spoofed tenant request must be rejected prior to executing next");
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        context.Response.ContentType.Should().Be("application/problem+json");
    }
}
