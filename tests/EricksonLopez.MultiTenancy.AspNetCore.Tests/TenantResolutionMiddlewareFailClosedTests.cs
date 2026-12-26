// Copyright © Erickson Lopez. MIT License.
using System.IO;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public class TenantResolutionMiddlewareFailClosedTests
{
    [Fact]
    public async Task RequireTenant_True_With_UnresolvedTenant_Should_Return_401_ProblemDetails()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
        {
            RequireTenant = true
        });

        bool nextCalled = false;
        var middleware = new TenantResolutionMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<TenantResolutionMiddleware>.Instance,
            options);

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        var store = Substitute.For<ITenantStore>();
        var accessor = Substitute.For<ITenantContextAccessor>();

        await middleware.InvokeAsync(context, [], store, accessor);

        nextCalled.Should().BeFalse("Middleware should short-circuit when RequireTenant is true and no tenant is resolved.");
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.ContentType.Should().Be("application/problem+json");

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        body.Should().Contain("Unauthorized");
        body.Should().Contain("Tenant context could not be resolved from request and RequireTenant is true.");
    }

    [Fact]
    public async Task RequireTenant_True_With_AllowAnonymousTenant_Should_PassThrough()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
        {
            RequireTenant = true
        });

        bool nextCalled = false;
        var middleware = new TenantResolutionMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<TenantResolutionMiddleware>.Instance,
            options);

        var context = new DefaultHttpContext();
        var endpoint = new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()),
            "AnonymousEndpoint");
        context.SetEndpoint(endpoint);

        var store = Substitute.For<ITenantStore>();
        var accessor = Substitute.For<ITenantContextAccessor>();

        await middleware.InvokeAsync(context, [], store, accessor);

        nextCalled.Should().BeTrue("Anonymous endpoint should bypass RequireTenant fail-closed check.");
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task RequireTenant_False_With_UnresolvedTenant_Should_PassThrough()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
        {
            RequireTenant = false
        });

        bool nextCalled = false;
        var middleware = new TenantResolutionMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<TenantResolutionMiddleware>.Instance,
            options);

        var context = new DefaultHttpContext();
        var store = Substitute.For<ITenantStore>();
        var accessor = Substitute.For<ITenantContextAccessor>();

        await middleware.InvokeAsync(context, [], store, accessor);

        nextCalled.Should().BeTrue("When RequireTenant is false, requests without resolved tenant should continue pipeline.");
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }
}
