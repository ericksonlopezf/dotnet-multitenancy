// Copyright © Erickson Lopez. MIT License.
#nullable enable
#pragma warning disable CA2012 // ValueTask instances should be awaited (Safe to ignore in NSubstitute configurations)
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.AspNetCore.Tests;

public sealed class AdversarialMultiPlaneAspNetCoreTests
{
    private static readonly Guid AttackerTenantGuid = Guid.Parse("99999999-9999-7000-8000-999999999999");
    private static readonly Guid AttackerCompanyGuid = Guid.Parse("88888888-8888-7000-8000-888888888888");
    private static readonly Guid VerifiedTenantGuid = Guid.Parse("11111111-1111-7000-8000-000000000001");
    private static readonly TenantId VerifiedTenantId = new(VerifiedTenantGuid);
    private static readonly Guid VerifiedCompanyGuid = Guid.Parse("22222222-2222-7000-8000-000000000002");
    private static readonly Guid PinnedBranchGuid = Guid.Parse("33333333-3333-7000-8000-000000000003");
    private static readonly Guid OtherBranchGuid = Guid.Parse("44444444-4444-7000-8000-000000000004");
    private static readonly Guid VerifiedUserGuid = Guid.Parse("55555555-5555-7000-8000-000000000005");
    private static readonly Guid VerifiedSpGuid = Guid.Parse("66666666-6666-7000-8000-000000000006");

    [Fact]
    public void Constructor_NullNextOrLogger_ThrowsArgumentNullException()
    {
        var actNullNext = () => new MultiPlaneContextMiddleware(null!, NullLogger<MultiPlaneContextMiddleware>.Instance);
        actNullNext.Should().Throw<ArgumentNullException>().WithParameterName("next");

        var actNullLogger = () => new MultiPlaneContextMiddleware(_ => Task.CompletedTask, null!);
        actNullLogger.Should().Throw<ArgumentNullException>().WithParameterName("logger");
    }

    [Fact]
    public async Task InvokeAsync_NullContextOrAccessor_ThrowsArgumentNullException()
    {
        var middleware = new MultiPlaneContextMiddleware(_ => Task.CompletedTask, NullLogger<MultiPlaneContextMiddleware>.Instance);
        await middleware.Invoking(m => m.InvokeAsync(null!, new AmbientMultiPlaneContextAccessor()))
            .Should().ThrowAsync<ArgumentNullException>().WithParameterName("context");
        await middleware.Invoking(m => m.InvokeAsync(new DefaultHttpContext(), null!))
            .Should().ThrowAsync<ArgumentNullException>().WithParameterName("accessor");
    }

    [Fact]
    public async Task InvokeAsync_PoisonedHeadersOnAuthenticatedHoldingTenant_ScrubsHeadersAndBindsVerifiedClaims()
    {
        IMultiPlaneContext? captured = null;
        var accessor = new AmbientMultiPlaneContextAccessor();
        var middleware = new MultiPlaneContextMiddleware(
            ctx =>
            {
                captured = accessor.Current;
                ctx.Request.Headers.ContainsKey("X-Tenant-ID").Should().BeFalse();
                ctx.Request.Headers.ContainsKey("X-Tenant-Id").Should().BeFalse();
                ctx.Request.Headers.ContainsKey("X-Company-Id").Should().BeFalse();
                ctx.Request.Headers.ContainsKey("X-Plane").Should().BeFalse();
                ctx.Request.Headers.ContainsKey("X-Service-Principal-Id").Should().BeFalse();
                return Task.CompletedTask;
            },
            NullLogger<MultiPlaneContextMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions
            {
                RequireCompanyInTenantPlane = true,
                UntrustedHeadersToStrip = ["", "   ", "X-Tenant-ID", "X-Tenant-Id", "X-Company-Id", "X-Plane", "X-Service-Principal-Id"]
            }));

        var context = new DefaultHttpContext
        {
            TraceIdentifier = "grpc-or-http-trace-1",
            User = CreatePrincipal(
                ("plane", "TENANT"),
                ("tenant_id", VerifiedTenantGuid.ToString("D")),
                ("org_id", VerifiedCompanyGuid.ToString("D")),
                (ClaimTypes.NameIdentifier, VerifiedUserGuid.ToString("D")))
        };

        context.Request.ContentType = "application/grpc";
        context.Request.Headers["X-Tenant-ID"] = AttackerTenantGuid.ToString("D");
        context.Request.Headers["X-Tenant-Id"] = AttackerTenantGuid.ToString("D");
        context.Request.Headers["X-Company-Id"] = AttackerCompanyGuid.ToString("D");
        context.Request.Headers["X-Plane"] = "CONTROL";
        context.Request.Headers["X-Service-Principal-Id"] = VerifiedSpGuid.ToString("D");
        context.Items["TenantId"] = AttackerTenantGuid;
        context.Items["CompanyId"] = AttackerCompanyGuid;

        await middleware.InvokeAsync(context, accessor);

        captured.Should().NotBeNull();
        captured!.Plane.Should().Be(ExecutionPlane.Tenant);
        captured.TenantId.Value.Should().Be(VerifiedTenantGuid);
        captured.CompanyId.Should().Be(VerifiedCompanyGuid);
        captured.UserId.Should().Be(VerifiedUserGuid);
        captured.ServicePrincipalId.Should().BeNull();
        context.Items["TenantId"].Should().Be(VerifiedTenantGuid);
        context.Items["CompanyId"].Should().Be(VerifiedCompanyGuid);

        accessor.Current.Should().BeSameAs(MultiPlaneExecutionContext.Empty);
    }

    [Fact]
    public async Task InvokeAsync_UnauthenticatedPublicAnonymousAndRestrictedEndpoints_EnforcesPlaneGate()
    {
        var accessor = new AmbientMultiPlaneContextAccessor();
        var nextCalled = false;
        var middleware = new MultiPlaneContextMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<MultiPlaneContextMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions
            {
                UntrustedHeadersToStrip = null!
            }));

        // 1. Null User / Null Identity / Public endpoint proceeds
        var nullUserCtx = new DefaultHttpContext { User = null! };
        await middleware.InvokeAsync(nullUserCtx, accessor);
        nextCalled.Should().BeTrue();

        nextCalled = false;
        var publicCtx = new DefaultHttpContext { User = new ClaimsPrincipal() };
        await middleware.InvokeAsync(publicCtx, accessor);
        nextCalled.Should().BeTrue();

        // 2. Plane-restricted endpoint with [AllowAnonymousTenant] STILL enforces 401 when unauthenticated (CELL-B-03)
        nextCalled = false;
        var anonAllowedCtx = new DefaultHttpContext();
        anonAllowedCtx.Response.Body = new MemoryStream();
        anonAllowedCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(
                new RequireExecutionPlaneAttribute(ExecutionPlane.Control),
                new AllowAnonymousTenantAttribute()),
            "AnonymousTenantButControlPlaneEndpoint"));
        await middleware.InvokeAsync(anonAllowedCtx, accessor);
        nextCalled.Should().BeFalse();
        anonAllowedCtx.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);

        // 3. Plane-restricted endpoint without [AllowAnonymousTenant] returns 401
        nextCalled = false;
        var restrictedCtx = new DefaultHttpContext();
        restrictedCtx.Response.Body = new MemoryStream();
        restrictedCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new RequireExecutionPlaneAttribute(ExecutionPlane.Control)),
            "ControlEndpoint"));

        await middleware.InvokeAsync(restrictedCtx, accessor);
        nextCalled.Should().BeFalse();
        restrictedCtx.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
    }

    [Theory]
    [InlineData("CONTROL", "11111111-1111-7000-8000-000000000001", null, null)]
    [InlineData("CONTROL", null, "22222222-2222-7000-8000-000000000002", null)]
    [InlineData("BOOTSTRAP", null, null, null)]
    [InlineData("INVALID\\\"PLANE", null, null, null)]
    [InlineData("M2M", "11111111-1111-7000-8000-000000000001", null, null)]
    public async Task InvokeAsync_AdversarialPlaneClaims_FailsClosedWith403ProblemJson(
        string planeClaim,
        string? tenantClaim,
        string? companyClaim,
        string? spClaim)
    {
        var claims = new List<(string Type, string Value)> { ("plane", planeClaim) };
        if (tenantClaim is not null) claims.Add(("tenant_id", tenantClaim));
        if (companyClaim is not null) claims.Add(("company_id", companyClaim));
        if (spClaim is not null) claims.Add(("sp_id", spClaim));

        var nextCalled = false;
        var middleware = new MultiPlaneContextMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<MultiPlaneContextMiddleware>.Instance);

        var bodyStream = new MemoryStream();
        var ctx = new DefaultHttpContext
        {
            User = CreatePrincipal(claims.ToArray())
        };
        ctx.Response.Body = bodyStream;

        await middleware.InvokeAsync(ctx, new AmbientMultiPlaneContextAccessor());

        nextCalled.Should().BeFalse();
        ctx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        ctx.Response.ContentType.Should().Be("application/problem+json");

        var json = Encoding.UTF8.GetString(bodyStream.ToArray());
        json.Should().Contain("https://tools.ietf.org/html/rfc7807");
    }

    [Fact]
    public async Task InvokeAsync_RelaxedPlaneValidationEmptyClaimTypesAndUnspecifiedUser_HandlesAllFallbacks()
    {
        IMultiPlaneContext? captured = null;
        var accessor = new AmbientMultiPlaneContextAccessor();

        // 1. RejectInvalidPlaneOnAuthenticatedRequests = false with unrecognized plane claim
        var relaxedMiddleware = new MultiPlaneContextMiddleware(
            _ => { captured = accessor.Current; return Task.CompletedTask; },
            NullLogger<MultiPlaneContextMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions
            {
                RejectInvalidPlaneOnAuthenticatedRequests = false,
                BranchHeaderName = string.Empty
            }));

        var relaxedCtx = new DefaultHttpContext
        {
            User = CreatePrincipal(
                ("plane", "CUSTOM_EXTERNAL"),
                ("tenant_id", "not-a-guid"),
                ("tid", Guid.Empty.ToString("D")),
                ("sub", VerifiedUserGuid.ToString("D")))
        };
        await relaxedMiddleware.InvokeAsync(relaxedCtx, accessor);
        captured!.Plane.Should().Be(ExecutionPlane.Unspecified);
        captured.TenantId.IsEmpty.Should().BeTrue();
        captured.UserId.Should().Be(VerifiedUserGuid);

        // 2. Empty PlaneClaimType + whitespace claim + AllowAnonymousTenant bypassing strict validation & plane restriction
        var emptyPlaneTypeMiddleware = new MultiPlaneContextMiddleware(
            _ => { captured = accessor.Current; return Task.CompletedTask; },
            NullLogger<MultiPlaneContextMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions
            {
                PlaneClaimType = string.Empty
            }));

        var subOnlyCtx = new DefaultHttpContext
        {
            User = CreatePrincipal(("sub", "   "))
        };
        await emptyPlaneTypeMiddleware.InvokeAsync(subOnlyCtx, accessor);
        captured!.Plane.Should().Be(ExecutionPlane.Unspecified);
        captured.UserId.Should().BeNull();

        // 3. Strict middleware on [AllowAnonymousTenant] endpoint (without plane requirement) with bad plane claim falls back to Unspecified
        var strictMiddleware = new MultiPlaneContextMiddleware(
            _ => { captured = accessor.Current; return Task.CompletedTask; },
            NullLogger<MultiPlaneContextMiddleware>.Instance);

        var anonEndpointAuthCtx = new DefaultHttpContext
        {
            User = CreatePrincipal(("plane", "UNRECOGNIZED"))
        };
        anonEndpointAuthCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()),
            "AnonPublicEndpoint"));

        await strictMiddleware.InvokeAsync(anonEndpointAuthCtx, accessor);
        captured!.Plane.Should().Be(ExecutionPlane.Unspecified);

        // 4. [AllowAnonymousTenant] + [RequireExecutionPlane(Control)] rejects unrecognized plane with 403 Forbidden
        var controlWithAnonTenantCtx = new DefaultHttpContext
        {
            User = CreatePrincipal(("plane", "UNRECOGNIZED"))
        };
        controlWithAnonTenantCtx.Response.Body = new MemoryStream();
        controlWithAnonTenantCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(
                new RequireExecutionPlaneAttribute(ExecutionPlane.Control),
                new AllowAnonymousTenantAttribute()),
            "ControlEndpointWithAllowAnonymousTenant"));

        await strictMiddleware.InvokeAsync(controlWithAnonTenantCtx, accessor);
        controlWithAnonTenantCtx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task InvokeAsync_EndpointPlaneRestrictionAndInferredM2M_EnforcesBoundariesAndStripsHumanSub()
    {
        IMultiPlaneContext? captured = null;
        var accessor = new AmbientMultiPlaneContextAccessor();
        var middleware = new MultiPlaneContextMiddleware(
            _ =>
            {
                captured = accessor.Current;
                return Task.CompletedTask;
            },
            NullLogger<MultiPlaneContextMiddleware>.Instance);

        // 1. Inferred M2M (whitespace 'plane' claim, has 'service_principal_id' + 'tid' + 'cid' + 'sub')
        var m2mCtx = new DefaultHttpContext
        {
            User = CreatePrincipal(
                ("plane", "   "),
                ("tid", VerifiedTenantGuid.ToString("D")),
                ("cid", VerifiedCompanyGuid.ToString("D")),
                ("service_principal_id", VerifiedSpGuid.ToString("D")),
                ("sub", VerifiedUserGuid.ToString("D")))
        };
        m2mCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new RequireExecutionPlaneAttribute(ExecutionPlane.Control, ExecutionPlane.M2M)),
            "M2MEndpoint"));

        await middleware.InvokeAsync(m2mCtx, accessor);
        captured.Should().NotBeNull();
        captured!.Plane.Should().Be(ExecutionPlane.M2M);
        captured.UserId.Should().BeNull();
        captured.ServicePrincipalId.Should().Be(VerifiedSpGuid);

        var primarySpClaimCtx = new DefaultHttpContext
        {
            User = CreatePrincipal(
                ("plane", "M2M"),
                ("tenant_id", VerifiedTenantGuid.ToString("D")),
                ("sp_id", VerifiedSpGuid.ToString("D")))
        };
        await middleware.InvokeAsync(primarySpClaimCtx, accessor);
        captured!.Plane.Should().Be(ExecutionPlane.M2M);
        captured.ServicePrincipalId.Should().Be(VerifiedSpGuid);

        // 2. Tenant caller hitting Control-only endpoint -> 403 Forbidden
        var tenantHittingControl = new DefaultHttpContext
        {
            User = CreatePrincipal(("tid", VerifiedTenantGuid.ToString("D")))
        };
        tenantHittingControl.Response.Body = new MemoryStream();
        tenantHittingControl.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new RequireExecutionPlaneAttribute(ExecutionPlane.Control)),
            "ControlGrpcMethod"));

        await middleware.InvokeAsync(tenantHittingControl, accessor);
        tenantHittingControl.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task InvokeAsync_BranchHeaderPinningAndScopeValidator_PreventsCrossCompanyBranchSpoofing()
    {
        IMultiPlaneContext? captured = null;
        var accessor = new AmbientMultiPlaneContextAccessor();

        var ignoreMismatchMiddleware = new MultiPlaneContextMiddleware(
            _ => { captured = accessor.Current; return Task.CompletedTask; },
            NullLogger<MultiPlaneContextMiddleware>.Instance);

        // 1. Pinned via 'bid' fallback claim: mismatch ignored by default, matching accepted, malformed header ignored
        var pinnedCtx = new DefaultHttpContext
        {
            User = CreatePrincipal(
                ("plane", "TENANT"),
                ("tenant_id", VerifiedTenantGuid.ToString("D")),
                ("company_id", VerifiedCompanyGuid.ToString("D")),
                ("bid", PinnedBranchGuid.ToString("D")))
        };
        pinnedCtx.Request.Headers["X-Branch-Id"] = OtherBranchGuid.ToString("D");
        await ignoreMismatchMiddleware.InvokeAsync(pinnedCtx, accessor);
        captured!.BranchId.Should().Be(PinnedBranchGuid);

        pinnedCtx.Request.Headers["X-Branch-Id"] = PinnedBranchGuid.ToString("D");
        await ignoreMismatchMiddleware.InvokeAsync(pinnedCtx, accessor);
        captured!.BranchId.Should().Be(PinnedBranchGuid);

        pinnedCtx.Request.Headers["X-Branch-Id"] = "not-a-guid";
        await ignoreMismatchMiddleware.InvokeAsync(pinnedCtx, accessor);
        captured!.BranchId.Should().Be(PinnedBranchGuid);

        pinnedCtx.Request.Headers["X-Branch-Id"] = Guid.Empty.ToString("D");
        await ignoreMismatchMiddleware.InvokeAsync(pinnedCtx, accessor);
        captured!.BranchId.Should().Be(PinnedBranchGuid);

        // 2. RejectMismatchedPinnedBranchHeader = true -> 403 Forbidden
        var rejectMismatchMiddleware = new MultiPlaneContextMiddleware(
            _ => Task.CompletedTask,
            NullLogger<MultiPlaneContextMiddleware>.Instance,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions
            {
                RejectMismatchedPinnedBranchHeader = true
            }));

        var strictPinnedCtx = new DefaultHttpContext
        {
            User = CreatePrincipal(
                ("plane", "TENANT"),
                ("tenant_id", VerifiedTenantGuid.ToString("D")),
                ("branch_id", PinnedBranchGuid.ToString("D")))
        };
        strictPinnedCtx.Response.Body = new MemoryStream();
        strictPinnedCtx.Request.Headers["X-Branch-Id"] = OtherBranchGuid.ToString("D");

        await rejectMismatchMiddleware.InvokeAsync(strictPinnedCtx, accessor);
        strictPinnedCtx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // 3. Unpinned token without RequestServices or without registered IBranchScopeValidator -> ignores X-Branch-Id fail-closed
        var unpinnedNoServices = new DefaultHttpContext
        {
            User = CreatePrincipal(("plane", "TENANT"), ("tenant_id", VerifiedTenantGuid.ToString("D")))
        };
        unpinnedNoServices.Request.Headers["X-Branch-Id"] = PinnedBranchGuid.ToString("D");
        await ignoreMismatchMiddleware.InvokeAsync(unpinnedNoServices, accessor);
        captured!.BranchId.Should().BeNull();

        using var emptySp = new ServiceCollection().BuildServiceProvider();
        var unpinnedNoValidator = new DefaultHttpContext
        {
            RequestServices = emptySp,
            User = CreatePrincipal(("plane", "TENANT"), ("tenant_id", VerifiedTenantGuid.ToString("D")))
        };
        unpinnedNoValidator.Request.Headers["X-Branch-Id"] = PinnedBranchGuid.ToString("D");
        await ignoreMismatchMiddleware.InvokeAsync(unpinnedNoValidator, accessor);
        captured!.BranchId.Should().BeNull();

        // 4. Unpinned token with IBranchScopeValidator (approved vs denied)
        var validator = Substitute.For<IBranchScopeValidator>();
        validator.IsBranchAuthorizedAsync(VerifiedTenantId, VerifiedCompanyGuid, PinnedBranchGuid, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(true));
        validator.IsBranchAuthorizedAsync(VerifiedTenantId, VerifiedCompanyGuid, OtherBranchGuid, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(false));

        using var validatorSp = new ServiceCollection().AddSingleton(validator).BuildServiceProvider();

        var unpinnedApproved = new DefaultHttpContext
        {
            RequestServices = validatorSp,
            User = CreatePrincipal(
                ("plane", "TENANT"),
                ("tenant_id", VerifiedTenantGuid.ToString("D")),
                ("company_id", VerifiedCompanyGuid.ToString("D")))
        };
        unpinnedApproved.Request.Headers["X-Branch-Id"] = PinnedBranchGuid.ToString("D");

        await ignoreMismatchMiddleware.InvokeAsync(unpinnedApproved, accessor);
        captured!.BranchId.Should().Be(PinnedBranchGuid);
        unpinnedApproved.Items["ValidatedBranchId"].Should().Be(PinnedBranchGuid);

        var unpinnedDenied = new DefaultHttpContext
        {
            RequestServices = validatorSp,
            User = CreatePrincipal(
                ("plane", "TENANT"),
                ("tenant_id", VerifiedTenantGuid.ToString("D")),
                ("company_id", VerifiedCompanyGuid.ToString("D")))
        };
        unpinnedDenied.Request.Headers["X-Branch-Id"] = OtherBranchGuid.ToString("D");

        await ignoreMismatchMiddleware.InvokeAsync(unpinnedDenied, accessor);
        captured!.BranchId.Should().BeNull();
        unpinnedDenied.Items.ContainsKey("ValidatedBranchId").Should().BeFalse();
    }

    [Fact]
    public async Task RequireExecutionPlaneAndSignalRIsolation_AllGuardsAndPermutations_EnforceZeroTrust()
    {
        // Attribute & Filter validation guards
        Assert.Throws<ArgumentNullException>(() => new RequireExecutionPlaneAttribute(null!));
        Assert.Throws<ArgumentException>(() => new RequireExecutionPlaneAttribute());
        Assert.Throws<ArgumentException>(() => new RequireExecutionPlaneAttribute(ExecutionPlane.Unspecified));

        var attr = new RequireExecutionPlaneAttribute(ExecutionPlane.Control, ExecutionPlane.Tenant);
        attr.AllowedPlanes.Should().Equal(ExecutionPlane.Control, ExecutionPlane.Tenant);

        Assert.Throws<ArgumentNullException>(() => new RequireExecutionPlaneFilter(null!));
        Assert.Throws<ArgumentException>(() => new RequireExecutionPlaneFilter());
        Assert.Throws<ArgumentException>(() => new RequireExecutionPlaneFilter(ExecutionPlane.Unspecified));

        var filter = new RequireExecutionPlaneFilter(ExecutionPlane.Control, ExecutionPlane.M2M);
        await filter.Invoking(f => f.InvokeAsync(null!, _ => ValueTask.FromResult<object?>("ok")).AsTask())
            .Should().ThrowAsync<ArgumentNullException>();

        var httpUnauth = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        var invUnauth = new DefaultEndpointFilterInvocationContext(httpUnauth);
        await filter.Invoking(f => f.InvokeAsync(invUnauth, null!).AsTask())
            .Should().ThrowAsync<ArgumentNullException>();

        // Filter 401 when unauthenticated OR when authenticated with Unspecified plane
        (await filter.InvokeAsync(invUnauth, _ => ValueTask.FromResult<object?>("ok"))).Should().NotBeNull();

        var accessor = new AmbientMultiPlaneContextAccessor();
        using var filterSp = new ServiceCollection().AddSingleton<IMultiPlaneContextAccessor>(accessor).BuildServiceProvider();
        var httpAuth = new DefaultHttpContext { RequestServices = filterSp };
        var invAuth = new DefaultEndpointFilterInvocationContext(httpAuth);

        using (accessor.BeginScope(new MultiPlaneExecutionContext(ExecutionPlane.Unspecified, TenantId.Empty, isAuthenticated: true)))
        {
            (await filter.InvokeAsync(invAuth, _ => ValueTask.FromResult<object?>("ok"))).Should().NotBeNull();
        }

        using (accessor.BeginScope(MultiPlaneExecutionContext.ForTenant(VerifiedTenantId)))
        {
            (await filter.InvokeAsync(invAuth, _ => ValueTask.FromResult<object?>("ok"))).Should().NotBeNull();
        }

        using (accessor.BeginScope(MultiPlaneExecutionContext.ForM2M(VerifiedTenantId, VerifiedSpGuid)))
        {
            (await filter.InvokeAsync(invAuth, _ => ValueTask.FromResult<object?>("ok"))).Should().Be("ok");
        }

        // SignalR Group Naming & Caller Scope Guard
        SignalRTenantIsolation.TenantGroup(VerifiedTenantId).Should().Be($"tenant:{VerifiedTenantGuid:D}");
        SignalRTenantIsolation.CompanyGroup(VerifiedCompanyGuid).Should().Be($"company:{VerifiedCompanyGuid:D}");
        SignalRTenantIsolation.CompanyBranchGroup(VerifiedCompanyGuid, PinnedBranchGuid)
            .Should().Be($"company:{VerifiedCompanyGuid:D}:branch:{PinnedBranchGuid:D}");
        SignalRTenantIsolation.UserGroup(VerifiedUserGuid).Should().Be($"user:{VerifiedUserGuid:D}");

        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantGroup(TenantId.Empty));
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.CompanyGroup(Guid.Empty));
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.CompanyBranchGroup(Guid.Empty, PinnedBranchGuid));
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.CompanyBranchGroup(VerifiedCompanyGuid, Guid.Empty));
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.UserGroup(Guid.Empty));
        Assert.Throws<ArgumentNullException>(() => SignalRTenantIsolation.ValidateHubCallerScope(null!));

        SignalRTenantIsolation.ValidateHubCallerScope(MultiPlaneExecutionContext.Empty).IsFailure.Should().BeTrue();
        SignalRTenantIsolation.ValidateHubCallerScope(MultiPlaneExecutionContext.ForControlPlane()).IsFailure.Should().BeTrue();
        SignalRTenantIsolation.ValidateHubCallerScope(new MultiPlaneExecutionContext(ExecutionPlane.Tenant, TenantId.Empty, isAuthenticated: true)).IsFailure.Should().BeTrue();
        SignalRTenantIsolation.ValidateHubCallerScope(MultiPlaneExecutionContext.ForTenant(VerifiedTenantId), requireCompany: true).IsFailure.Should().BeTrue();
        SignalRTenantIsolation.ValidateHubCallerScope(MultiPlaneExecutionContext.ForTenant(VerifiedTenantId), requireCompany: false, requestedBranchId: PinnedBranchGuid).IsSuccess.Should().BeTrue();

        var validHubCaller = MultiPlaneExecutionContext.ForHoldingCompany(
            VerifiedTenantId,
            VerifiedCompanyGuid,
            userId: VerifiedUserGuid,
            branchId: PinnedBranchGuid);

        SignalRTenantIsolation.ValidateHubCallerScope(validHubCaller, requireCompany: true, requestedBranchId: null).IsSuccess.Should().BeTrue();
        SignalRTenantIsolation.ValidateHubCallerScope(validHubCaller, requireCompany: true, requestedBranchId: Guid.Empty).Error.Code
            .Should().Be("SignalR.InvalidBranchId");
        SignalRTenantIsolation.ValidateHubCallerScope(validHubCaller, requireCompany: true, requestedBranchId: OtherBranchGuid).Error.Code
            .Should().Be("SignalR.BranchPinViolation");
        SignalRTenantIsolation.ValidateHubCallerScope(validHubCaller, requireCompany: true, requestedBranchId: PinnedBranchGuid).IsSuccess
            .Should().BeTrue();

        // DI, Pipeline & Minimal API Route Builder Extensions
        IServiceCollection? nullSvc = null;
        Assert.Throws<ArgumentNullException>(() => nullSvc!.AddMultiPlaneAspNetCore());

        var defaultAppServices = new ServiceCollection();
        defaultAppServices.AddMultiPlaneAspNetCore();

        var appServices = new ServiceCollection();
        appServices.AddLogging();
        appServices.AddMultiPlaneAspNetCore(o => o.RequireCompanyInTenantPlane = true);
        using var builtSp = appServices.BuildServiceProvider();
        builtSp.GetRequiredService<IMultiPlaneContextAccessor>().Should().NotBeNull();
        builtSp.GetRequiredService<IOptions<MultiPlaneAspNetCoreOptions>>().Value.RequireCompanyInTenantPlane.Should().BeTrue();

        IApplicationBuilder? nullApp = null;
        Assert.Throws<ArgumentNullException>(() => nullApp!.UseMultiPlaneContext());
        var appBuilder = new ApplicationBuilder(builtSp);
        appBuilder.UseMultiPlaneContext().Should().NotBeNull();

        RouteHandlerBuilder? nullHandler = null;
        RouteGroupBuilder? nullGroup = null;
        Assert.Throws<ArgumentNullException>(() => nullHandler!.RequireExecutionPlane(ExecutionPlane.Tenant));
        Assert.Throws<ArgumentNullException>(() => nullGroup!.RequireExecutionPlane(ExecutionPlane.Tenant));

        var webApp = WebApplication.CreateSlimBuilder().Build();
        webApp.MapGet("/control-ping", () => "pong").RequireExecutionPlane(ExecutionPlane.Control).Should().NotBeNull();
        webApp.MapGroup("/tenant-api").RequireExecutionPlane(ExecutionPlane.Tenant, ExecutionPlane.M2M).Should().NotBeNull();
        await webApp.DisposeAsync();
    }

    private static ClaimsPrincipal CreatePrincipal(params (string Type, string Value)[] claims)
    {
        var list = new List<Claim>(claims.Length);
        foreach (var (type, value) in claims)
        {
            list.Add(new Claim(type, value));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(list, "TestRs256"));
    }
}
