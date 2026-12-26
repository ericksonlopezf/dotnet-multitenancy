// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.AspNetCore;

/// <summary>
/// ASP.NET Core SignalR hub filter that re-hydrates per-invocation scoped <see cref="ITenantContextAccessor"/>
/// and <see cref="IMultiPlaneContextAccessor"/> state over persistent WebSocket/SSE connections and enforces
/// real-time fail-closed tenant <see cref="ITenantInfo.IsActive"/> checks on connection and every hub method invocation.
/// </summary>
public sealed class MultiTenantSignalRHubFilter : IHubFilter
{
    private const string _connectionTenantIdKey = "__MultiTenancy_SignalR_TenantId";
    private const string _connectionTenantSourceKey = "__MultiTenancy_SignalR_TenantSource";
    private const string _microsoftTenantIdClaimType = "http://schemas.microsoft.com/identity/claims/tenantid";

    private readonly TenantResolutionMiddlewareOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="MultiTenantSignalRHubFilter"/> class.
    /// </summary>
    /// <param name="options">Optional tenant resolution middleware options.</param>
    public MultiTenantSignalRHubFilter(IOptions<TenantResolutionMiddlewareOptions>? options = null)
    {
        _options = options?.Value ?? new TenantResolutionMiddlewareOptions();
    }

    /// <summary>
    /// Establishes and verifies the scoped tenant and multi-plane context when a SignalR client connects.
    /// </summary>
    /// <param name="context">The hub lifetime context for the connection.</param>
    /// <param name="next">The delegate representing the next filter or hub <c>OnConnectedAsync</c> method.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous connection filter operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="next"/> is <see langword="null"/>.</exception>
    /// <exception cref="HubException">Tenant resolution failed, claims conflicted, or the tenant is inactive or missing.</exception>
    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var resolvedId = await EstablishAndVerifyScopeAsync(
            context.Context,
            context.ServiceProvider,
            context.Hub,
            hubMethod: null).ConfigureAwait(false);

        using var scope = !resolvedId.IsEmpty
            ? TryOpenMultiPlaneScope(context.Context, context.ServiceProvider, resolvedId)
            : null;

        await next(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Re-hydrates and verifies the active tenant and multi-plane context before invoking a SignalR hub method.
    /// </summary>
    /// <param name="invocationContext">The hub method invocation context.</param>
    /// <param name="next">The delegate representing the next filter or target hub method.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) hub method invocation.
    /// The result contains the value returned by the hub method, or <see langword="null"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="invocationContext"/> or <paramref name="next"/> is <see langword="null"/>.</exception>
    /// <exception cref="HubException">Tenant resolution failed, claims conflicted, or the tenant is inactive or missing.</exception>
    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocationContext,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        ArgumentNullException.ThrowIfNull(invocationContext);
        ArgumentNullException.ThrowIfNull(next);

        var resolvedId = await EstablishAndVerifyScopeAsync(
            invocationContext.Context,
            invocationContext.ServiceProvider,
            invocationContext.Hub,
            invocationContext.HubMethod).ConfigureAwait(false);

        using var scope = !resolvedId.IsEmpty
            ? TryOpenMultiPlaneScope(invocationContext.Context, invocationContext.ServiceProvider, resolvedId)
            : null;

        return await next(invocationContext).ConfigureAwait(false);
    }

    /// <summary>
    /// Restores the connection-pinned tenant and multi-plane context (when active) during SignalR disconnection handling.
    /// </summary>
    /// <param name="context">The hub lifetime context for the disconnecting client.</param>
    /// <param name="exception">The exception that caused the disconnection, or <see langword="null"/> for a graceful close.</param>
    /// <param name="next">The delegate representing the next filter or hub <c>OnDisconnectedAsync</c> method.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous disconnection filter operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="next"/> is <see langword="null"/>.</exception>
    public async Task OnDisconnectedAsync(
        HubLifetimeContext context,
        Exception? exception,
        Func<HubLifetimeContext, Exception?, Task> next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        IDisposable? scope = null;
        try
        {
            if (context.Context.Items.TryGetValue(_connectionTenantIdKey, out var pinnedObj)
                && pinnedObj is TenantId pinnedId
                && !pinnedId.IsEmpty)
            {
                var source = context.Context.Items.TryGetValue(_connectionTenantSourceKey, out var srcObj) && srcObj is TenantResolutionSource s
                    ? s
                    : TenantResolutionSource.None;

                var tenantStore = context.ServiceProvider.GetService<ITenantStore>();
                if (tenantStore is not null)
                {
                    var storeResult = await tenantStore.GetTenantAsync(pinnedId, System.Threading.CancellationToken.None).ConfigureAwait(false);
                    if (storeResult.IsSuccess && storeResult.Value is { IsActive: true } activeTenant)
                    {
                        var tenantAccessor = context.ServiceProvider.GetService<ITenantContextAccessor>();
                        if (tenantAccessor is not null && tenantAccessor.TenantContext is null)
                        {
                            tenantAccessor.TenantContext = TenantContext.Create(activeTenant, source);
                        }

                        scope = TryOpenMultiPlaneScope(context.Context, context.ServiceProvider, pinnedId);
                    }
                }
            }

            await next(context, exception).ConfigureAwait(false);
        }
        finally
        {
            scope?.Dispose();
        }
    }

    private async ValueTask<TenantId> EstablishAndVerifyScopeAsync(
        HubCallerContext callerContext,
        IServiceProvider serviceProvider,
        Hub hub,
        MethodInfo? hubMethod)
    {
        var isAllowAnonymous = IsAllowAnonymousTenant(callerContext, hub, hubMethod);

        string? claimValue = null;
        if (callerContext.User is not null && HasAuthenticatedIdentity(callerContext.User))
        {
            if (!TryReadConsistentTenantClaim(callerContext.User, _options.TenantClaimType, out claimValue))
            {
                callerContext.Abort();
                throw new HubException("Authenticated SignalR principal carries multiple conflicting tenant claims.");
            }
        }

        var connectionTenantId = TenantId.Empty;
        var connectionSource = TenantResolutionSource.None;

        if (callerContext.Items.TryGetValue(_connectionTenantIdKey, out var pinnedObj)
            && pinnedObj is TenantId pinnedId
            && !pinnedId.IsEmpty)
        {
            connectionTenantId = pinnedId;
            if (callerContext.Items.TryGetValue(_connectionTenantSourceKey, out var srcObj) && srcObj is TenantResolutionSource pinnedSource)
            {
                connectionSource = pinnedSource;
            }
        }
        else
        {
            var handshakeContext = callerContext.GetHttpContext()?.RequestServices?.GetService<ITenantContextAccessor>()?.TenantContext
                ?? serviceProvider.GetService<ITenantContextAccessor>()?.TenantContext;

            if (handshakeContext?.Tenant is not null && !handshakeContext.Tenant.Id.IsEmpty)
            {
                connectionTenantId = handshakeContext.Tenant.Id;
                connectionSource = handshakeContext.Source;
            }
        }

        var resolvedId = TenantId.Empty;
        string? pendingSlugClaim = null;

        if (claimValue is not null)
        {
            if (TenantId.TryCreate(claimValue.AsSpan(), out var claimTid))
            {
                if (!connectionTenantId.IsEmpty && connectionTenantId != claimTid)
                {
                    callerContext.Abort();
                    throw new HubException("SignalR caller tenant claim conflicts with connection tenant scope.");
                }

                resolvedId = claimTid;
                if (connectionSource == TenantResolutionSource.None)
                {
                    connectionSource = TenantResolutionSource.JwtClaim;
                }
            }
            else
            {
                pendingSlugClaim = claimValue;
                resolvedId = connectionTenantId;
            }
        }
        else
        {
            resolvedId = connectionTenantId;
        }

        ITenantInfo? resolvedTenant = null;
        var tenantStore = serviceProvider.GetService<ITenantStore>();

        if (resolvedId.IsEmpty && pendingSlugClaim is not null)
        {
            var lookupStore = serviceProvider.GetService<ITenantLookupStore>() ?? (tenantStore as ITenantLookupStore);
            if (lookupStore is not null)
            {
                var lookupResult = await lookupStore
                    .GetTenantByIdentifierAsync(pendingSlugClaim, callerContext.ConnectionAborted)
                    .ConfigureAwait(false);

                if (lookupResult.IsSuccess && lookupResult.Value is not null)
                {
                    resolvedTenant = lookupResult.Value;
                    resolvedId = lookupResult.Value.Id;
                    connectionSource = TenantResolutionSource.JwtClaim;
                }
            }
        }

        if (resolvedId.IsEmpty)
        {
            if (isAllowAnonymous)
            {
                return TenantId.Empty;
            }

            callerContext.Abort();
            throw new HubException("A valid resolved tenant context is required for SignalR hub execution.");
        }

        if (resolvedTenant is null)
        {
            if (tenantStore is not null)
            {
                var storeResult = await tenantStore.GetTenantAsync(resolvedId, callerContext.ConnectionAborted).ConfigureAwait(false);
                if (storeResult.IsFailure || storeResult.Value is null)
                {
                    if (isAllowAnonymous && !_options.FailOnStoreMiss)
                    {
                        return TenantId.Empty;
                    }

                    callerContext.Abort();
                    throw new HubException(storeResult.IsFailure
                        ? storeResult.Error.Description
                        : $"Tenant '{resolvedId}' was not found.");
                }

                resolvedTenant = storeResult.Value;
            }
            else
            {
                if (pendingSlugClaim is not null)
                {
                    callerContext.Abort();
                    throw new HubException("Cannot verify non-GUID SignalR tenant claim without a registered ITenantStore.");
                }

                resolvedTenant = new TenantInfo(resolvedId, resolvedId.ToString());
            }
        }

        if (pendingSlugClaim is not null
            && !string.Equals(pendingSlugClaim, resolvedTenant.Name, StringComparison.OrdinalIgnoreCase))
        {
            callerContext.Abort();
            throw new HubException("SignalR caller tenant claim conflicts with connection tenant scope.");
        }

        if (!resolvedTenant.IsActive && _options.RejectInactiveTenants)
        {
            if (isAllowAnonymous)
            {
                return TenantId.Empty;
            }

            callerContext.Abort();
            throw new HubException($"Tenant '{resolvedId}' is marked as inactive or suspended.");
        }

        callerContext.Items[_connectionTenantIdKey] = resolvedId;
        callerContext.Items[_connectionTenantSourceKey] = connectionSource;

        var tenantAccessor = serviceProvider.GetService<ITenantContextAccessor>();
        if (tenantAccessor is not null && tenantAccessor.TenantContext is null)
        {
            tenantAccessor.TenantContext = TenantContext.Create(resolvedTenant, connectionSource);
        }

        return resolvedId;
    }

    private static IDisposable? TryOpenMultiPlaneScope(
        HubCallerContext callerContext,
        IServiceProvider serviceProvider,
        TenantId resolvedId)
    {
        var multiPlaneAccessor = serviceProvider.GetService<IMultiPlaneContextAccessor>();
        if (multiPlaneAccessor is null || multiPlaneAccessor.Current.Plane != ExecutionPlane.Unspecified)
        {
            return null;
        }

        Guid? companyId = null;
        Guid? branchId = null;
        Guid? userId = null;
        var isAuthenticated = HasAuthenticatedIdentity(callerContext.User);

        if (isAuthenticated && callerContext.User is not null)
        {
            companyId = TryReadAuthenticatedGuidClaim(callerContext.User, "company_id", "cid", "org_id");
            branchId = TryReadAuthenticatedGuidClaim(callerContext.User, "branch_id", "bid", null);
            userId = TryReadAuthenticatedGuidClaim(callerContext.User, ClaimTypes.NameIdentifier, "sub", null);
        }

        var mpContext = MultiPlaneExecutionContext.ForTenant(
            tenantId: resolvedId,
            companyId: companyId,
            userId: userId,
            branchId: branchId,
            correlationId: callerContext.ConnectionId,
            isAuthenticated: isAuthenticated,
            isBackgroundExecution: false);

        return multiPlaneAccessor.BeginScope(mpContext);
    }

    private static bool IsAllowAnonymousTenant(HubCallerContext callerContext, Hub hub, MethodInfo? hubMethod) =>
        Attribute.IsDefined(hub.GetType(), typeof(AllowAnonymousTenantAttribute), inherit: true)
        || (hubMethod is not null && Attribute.IsDefined(hubMethod, typeof(AllowAnonymousTenantAttribute), inherit: true))
        || (callerContext.GetHttpContext()?.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymousTenantMetadata>() is not null);

    private static bool HasAuthenticatedIdentity(ClaimsPrincipal? principal)
    {
        if (principal is null)
        {
            return false;
        }

        foreach (var identity in principal.Identities)
        {
            if (identity is { IsAuthenticated: true })
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadConsistentTenantClaim(
        ClaimsPrincipal principal,
        string? primaryClaimType,
        out string? claimValue)
    {
        claimValue = null;
        var firstTid = TenantId.Empty;

        foreach (var identity in principal.Identities)
        {
            if (identity is { IsAuthenticated: true })
            {
                foreach (var claim in identity.Claims)
                {
                    if (IsTenantClaimType(claim.Type, primaryClaimType) && !string.IsNullOrWhiteSpace(claim.Value))
                    {
                        var trimmed = claim.Value.Trim();
                        if (claimValue is null)
                        {
                            claimValue = trimmed;
                            _ = TenantId.TryCreate(trimmed.AsSpan(), out firstTid);
                        }
                        else if (!firstTid.IsEmpty && TenantId.TryCreate(trimmed.AsSpan(), out var candidateTid))
                        {
                            if (candidateTid != firstTid)
                            {
                                claimValue = null;
                                return false;
                            }
                        }
                        else if (!string.Equals(claimValue, trimmed, StringComparison.OrdinalIgnoreCase))
                        {
                            claimValue = null;
                            return false;
                        }
                    }
                }
            }
        }

        return true;
    }

    private static bool IsTenantClaimType(string claimType, string? primaryClaimType) =>
        (!string.IsNullOrWhiteSpace(primaryClaimType) && string.Equals(claimType, primaryClaimType, StringComparison.OrdinalIgnoreCase))
        || string.Equals(claimType, "tid", StringComparison.OrdinalIgnoreCase)
        || string.Equals(claimType, "tenant", StringComparison.OrdinalIgnoreCase)
        || string.Equals(claimType, _microsoftTenantIdClaimType, StringComparison.OrdinalIgnoreCase);

    private static Guid? TryReadAuthenticatedGuidClaim(ClaimsPrincipal principal, string type1, string? type2, string? type3)
    {
        foreach (var identity in principal.Identities)
        {
            if (identity is not { IsAuthenticated: true })
            {
                continue;
            }

            foreach (var claim in identity.Claims)
            {
                if ((string.Equals(claim.Type, type1, StringComparison.OrdinalIgnoreCase)
                     || (type2 is not null && string.Equals(claim.Type, type2, StringComparison.OrdinalIgnoreCase))
                     || (type3 is not null && string.Equals(claim.Type, type3, StringComparison.OrdinalIgnoreCase)))
                    && !string.IsNullOrWhiteSpace(claim.Value)
                    && Guid.TryParse(claim.Value.AsSpan().Trim(), out var parsed)
                    && parsed != Guid.Empty)
                {
                    return parsed;
                }
            }
        }

        return null;
    }
}
