// Copyright © Erickson Lopez. MIT License.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.AspNetCore.Strategies;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.AspNetCore;

/// <summary>
/// Intercepts HTTP requests to evaluate configured resolution strategies and bind the ambient tenant context.
/// </summary>
public sealed partial class TenantResolutionMiddleware
{
    private const string _problemJsonContentType = "application/problem+json";
    private const string _resolvedTenantItemsKey = "__TenantResolution_ResolvedTenant";
    private const string _microsoftTenantIdClaimType = "http://schemas.microsoft.com/identity/claims/tenantid";

    private static readonly Meter _meter = new("EricksonLopez.MultiTenancy", "3.1.0");
    private static readonly Counter<long> _spoofingAttempts = _meter.CreateCounter<long>(
        "multitenancy.security.spoofing_attempts",
        description: "Number of tenant spoofing attempts detected.");

    private readonly RequestDelegate _next;
    private readonly ILogger<TenantResolutionMiddleware> _logger;
    private readonly TenantResolutionMiddlewareOptions _options;

    /// <summary>
    /// Constructs the middleware that resolves tenant identity per HTTP request before downstream handlers execute.
    /// </summary>
    /// <param name="next">Downstream ASP.NET Core request delegate.</param>
    /// <param name="logger">Structured logger for resolution outcomes and spoofing diagnostics.</param>
    /// <param name="options">Optional configuration; defaults to <see cref="TenantResolutionMiddlewareOptions"/> when <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="next"/> or <paramref name="logger"/> is <see langword="null"/>.</exception>
    public TenantResolutionMiddleware(
        RequestDelegate next,
        ILogger<TenantResolutionMiddleware> logger,
        IOptions<TenantResolutionMiddlewareOptions>? options = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options?.Value ?? new TenantResolutionMiddlewareOptions();
    }

    /// <summary>
    /// Executes the middleware for the current HTTP request.
    /// </summary>
    /// <param name="context">The HTTP context for the current request.</param>
    /// <param name="strategies">The ordered collection of resolution strategies to evaluate.</param>
    /// <param name="tenantStore">The store used to retrieve tenant metadata.</param>
    /// <param name="accessor">The ambient tenant context accessor.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/>, <paramref name="strategies"/>, <paramref name="tenantStore"/>, or <paramref name="accessor"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantResolutionConflictException">Multiple strategies resolved different tenant identifiers for the same request and <see cref="TenantResolutionMiddlewareOptions.WriteProblemDetailsOnConflict"/> is <see langword="false"/>.</exception>
    public async Task InvokeAsync(
        HttpContext context,
        IEnumerable<ITenantResolutionStrategy> strategies,
        ITenantStore tenantStore,
        ITenantContextAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(tenantStore);
        ArgumentNullException.ThrowIfNull(accessor);

        context.Items.Remove(_resolvedTenantItemsKey);

        var cancellationToken = context.RequestAborted;
        var resolvedId = TenantId.Empty;
        string? resolvedBy = null;
        var resolvedSource = TenantResolutionSource.None;
        var isVerifiedGatewayStrategy = false;
        var hasUntrustedHeaderStrategy = false;

        foreach (var strategy in strategies)
        {
            var strategyResult = await strategy.ResolveTenantIdAsync(cancellationToken).ConfigureAwait(false);
            if (strategyResult.IsSuccess && !strategyResult.Value.IsEmpty)
            {
                if (!resolvedId.IsEmpty && resolvedId != strategyResult.Value)
                {
                    if (await HandleResolutionConflictAsync(context, resolvedBy, resolvedId, strategy, strategyResult.Value, cancellationToken).ConfigureAwait(false))
                    {
                        return;
                    }
                }

                resolvedId = strategyResult.Value;
                resolvedBy ??= strategy.StrategyName;
                if (resolvedSource == TenantResolutionSource.None && strategy.Source != TenantResolutionSource.None)
                {
                    resolvedSource = strategy.Source;
                }

                if (strategy is InternalGatewayHeaderTenantResolutionStrategy)
                {
                    isVerifiedGatewayStrategy = true;
                }
                else if (strategy.Source == TenantResolutionSource.Header)
                {
                    hasUntrustedHeaderStrategy = true;
                }
            }
        }

        string? pendingSlugClaimToVerify = null;

        if (_options.ValidateAuthenticatedPrincipalTenantClaim && HasAuthenticatedIdentity(context.User))
        {
            var isSuperAdmin = _options.AllowSuperAdminCrossTenantOverride &&
                !string.IsNullOrWhiteSpace(_options.SuperAdminRole) &&
                IsInRoleOnAuthenticatedIdentity(context.User!, _options.SuperAdminRole);

            if (!isSuperAdmin)
            {
                if (!TryReadConsistentPrincipalTenantClaim(
                        context.User!,
                        _options.TenantClaimType,
                        out var userTenantClaim))
                {
                    _spoofingAttempts.Add(1);
                    LogTenantMismatch(_logger, "conflicting-claims", resolvedId.IsEmpty ? "unresolved" : resolvedId.ToString());
                    await WriteProblemDetailsAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        "Forbidden",
                        "Authenticated principal carries multiple conflicting tenant claims.",
                        "Tenant.ConflictingClaims",
                        cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (!resolvedId.IsEmpty)
                {
                    if (userTenantClaim is not null)
                    {
                        if (TenantId.TryCreate(userTenantClaim.AsSpan(), out var claimTid))
                        {
                            if (claimTid != resolvedId)
                            {
                                _spoofingAttempts.Add(1);
                                var resolvedIdText = resolvedId.ToString();
                                LogTenantMismatch(_logger, userTenantClaim, resolvedIdText);
                                await WriteProblemDetailsAsync(
                                    context,
                                    StatusCodes.Status403Forbidden,
                                    "Forbidden",
                                    $"User identity is bound to tenant '{userTenantClaim}' but request was resolved to tenant '{resolvedIdText}'.",
                                    "Tenant.SpoofingDetected",
                                    cancellationToken).ConfigureAwait(false);
                                return;
                            }
                        }
                        else
                        {
                            pendingSlugClaimToVerify = userTenantClaim;
                        }
                    }
                    else if (resolvedSource == TenantResolutionSource.Header && (!isVerifiedGatewayStrategy || hasUntrustedHeaderStrategy))
                    {
                        _spoofingAttempts.Add(1);
                        LogUntrustedHeaderForAuthenticatedUser(_logger, resolvedId.ToString());
                        await WriteProblemDetailsAsync(
                            context,
                            StatusCodes.Status403Forbidden,
                            "Forbidden",
                            "Authenticated requests without a tenant claim cannot resolve tenant via untrusted headers.",
                            "Tenant.UntrustedHeader",
                            cancellationToken).ConfigureAwait(false);
                        return;
                    }
                }
            }
        }

        if (resolvedId.IsEmpty)
        {
            if (_options.RequireTenant)
            {
                if (IsAllowAnonymousTenantEndpoint(context))
                {
                    await _next(context).ConfigureAwait(false);
                    return;
                }

                LogTenantRequiredViolation(_logger);
                await WriteProblemDetailsAsync(
                    context,
                    StatusCodes.Status401Unauthorized,
                    "Unauthorized",
                    "Tenant context could not be resolved from request and RequireTenant is true.",
                    TenantErrors.Unresolved.Code,
                    cancellationToken).ConfigureAwait(false);
                return;
            }
        }
        else
        {
            ITenantInfo? resolvedTenant = null;
            if (context.Items.TryGetValue(_resolvedTenantItemsKey, out var stashedTenant) &&
                stashedTenant is ITenantInfo preFetched &&
                preFetched.Id == resolvedId)
            {
                resolvedTenant = preFetched;
            }

            if (resolvedTenant is null)
            {
                var storeResult = await tenantStore.GetTenantAsync(resolvedId, cancellationToken).ConfigureAwait(false);
                if (storeResult.IsSuccess)
                {
                    resolvedTenant = storeResult.Value;
                }
                else
                {
                    if (pendingSlugClaimToVerify is not null)
                    {
                        _spoofingAttempts.Add(1);
                        var resolvedIdText = resolvedId.ToString();
                        LogTenantMismatch(_logger, pendingSlugClaimToVerify, resolvedIdText);
                        await WriteProblemDetailsAsync(
                            context,
                            StatusCodes.Status403Forbidden,
                            "Forbidden",
                            $"User identity is bound to tenant '{pendingSlugClaimToVerify}' but request was resolved to tenant '{resolvedIdText}'.",
                            "Tenant.SpoofingDetected",
                            cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    if (storeResult.Error.Type == ErrorType.Failure)
                    {
                        LogTenantStoreFailure(_logger, resolvedId.ToString(), storeResult.Error.Description);
                        if (IsAllowAnonymousTenantEndpoint(context))
                        {
                            await _next(context).ConfigureAwait(false);
                            return;
                        }

                        await WriteProblemDetailsAsync(
                            context,
                            StatusCodes.Status503ServiceUnavailable,
                            "Service Unavailable",
                            storeResult.Error.Description,
                            storeResult.Error.Code,
                            cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    LogTenantNotFoundInStore(_logger, resolvedId.ToString(), storeResult.Error.Description);

                    if (_options.FailOnStoreMiss)
                    {
                        if (IsAllowAnonymousTenantEndpoint(context))
                        {
                            await _next(context).ConfigureAwait(false);
                            return;
                        }

                        var notFoundError = TenantErrors.NotFound(resolvedId);
                        await WriteProblemDetailsAsync(
                            context,
                            StatusCodes.Status404NotFound,
                            "Not Found",
                            notFoundError.Description,
                            notFoundError.Code,
                            cancellationToken).ConfigureAwait(false);
                        return;
                    }
                }
            }

            if (resolvedTenant is not null)
            {
                if (pendingSlugClaimToVerify is not null &&
                    !string.Equals(pendingSlugClaimToVerify, resolvedTenant.Name, StringComparison.OrdinalIgnoreCase))
                {
                    _spoofingAttempts.Add(1);
                    var resolvedIdText = resolvedId.ToString();
                    LogTenantMismatch(_logger, pendingSlugClaimToVerify, resolvedIdText);
                    await WriteProblemDetailsAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        "Forbidden",
                        $"User identity is bound to tenant '{pendingSlugClaimToVerify}' but request was resolved to tenant '{resolvedIdText}'.",
                        "Tenant.SpoofingDetected",
                        cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (!resolvedTenant.IsActive && _options.RejectInactiveTenants)
                {
                    if (IsAllowAnonymousTenantEndpoint(context))
                    {
                        await _next(context).ConfigureAwait(false);
                        return;
                    }

                    var inactiveError = TenantErrors.Inactive(resolvedId);
                    LogInactiveTenantRejected(_logger, resolvedId.ToString());
                    await WriteProblemDetailsAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        "Forbidden",
                        inactiveError.Description,
                        inactiveError.Code,
                        cancellationToken).ConfigureAwait(false);
                    return;
                }

                accessor.TenantContext = TenantContext.Create(resolvedTenant, resolvedSource);
            }
        }

        await _next(context).ConfigureAwait(false);
    }

    private static bool IsAllowAnonymousTenantEndpoint(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymousTenantMetadata>() is not null;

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

    private static bool IsInRoleOnAuthenticatedIdentity(ClaimsPrincipal principal, string role)
    {
        foreach (var identity in principal.Identities)
        {
            if (identity is { IsAuthenticated: true } && identity.HasClaim(identity.RoleClaimType, role))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadConsistentPrincipalTenantClaim(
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

    private async Task<bool> HandleResolutionConflictAsync(
        HttpContext context,
        string? resolvedBy,
        TenantId resolvedId,
        ITenantResolutionStrategy strategy,
        TenantId conflictedId,
        CancellationToken cancellationToken)
    {
        LogResolutionConflict(_logger, resolvedBy, resolvedId.ToString(), strategy.StrategyName, conflictedId.ToString());

        if (_options.WriteProblemDetailsOnConflict)
        {
            var conflictDetail = _options.IncludeStrategyDetailsInConflictResponse
                ? $"Tenant resolution conflict detected. First: '{resolvedId}' (by {resolvedBy}), Second: '{conflictedId}' (by {strategy.StrategyName})."
                : "Tenant resolution conflict detected: multiple strategies resolved conflicting tenant identifiers.";

            await WriteProblemDetailsAsync(
                context,
                StatusCodes.Status409Conflict,
                "Tenant Resolution Conflict",
                conflictDetail,
                "Tenant.ResolutionConflict",
                cancellationToken).ConfigureAwait(false);
            return true;
        }

        throw new TenantResolutionConflictException(
            $"Tenant resolution conflict detected. Multiple strategies resolved different tenant identifiers. First: '{resolvedId}' (by {resolvedBy}), Second: '{conflictedId}' (by {strategy.StrategyName}).",
            resolvedId,
            resolvedBy,
            conflictedId,
            strategy.StrategyName);
    }

    private static Task WriteProblemDetailsAsync(
        HttpContext context,
        int statusCode,
        string title,
        string detail,
        string? code,
        CancellationToken cancellationToken)
    {
        if (context.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = _problemJsonContentType;

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "https://tools.ietf.org/html/rfc7807");
            writer.WriteString("title", title);
            writer.WriteNumber("status", statusCode);
            writer.WriteString("detail", detail);
            if (!string.IsNullOrEmpty(code))
            {
                writer.WriteString("code", code);
            }

            writer.WriteEndObject();
        }

        return context.Response.Body.WriteAsync(buffer.WrittenMemory, cancellationToken).AsTask();
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Tenant resolution conflict: strategy '{Strategy1}' resolved tenant '{Tenant1}' but strategy '{Strategy2}' resolved tenant '{Tenant2}'.")]
    private static partial void LogResolutionConflict(ILogger logger, string? strategy1, string tenant1, string strategy2, string tenant2);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Tenant identifier '{TenantId}' resolved by strategy but not found in tenant store: {Reason}")]
    private static partial void LogTenantNotFoundInStore(ILogger logger, string tenantId, string reason);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Authenticated user tenant claim '{ClaimTenant}' does not match resolved request tenant '{ResolvedTenant}'.")]
    private static partial void LogTenantMismatch(ILogger logger, string claimTenant, string resolvedTenant);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Authenticated request lacking tenant claim attempted to resolve tenant '{ResolvedTenant}' via untrusted header.")]
    private static partial void LogUntrustedHeaderForAuthenticatedUser(ILogger logger, string resolvedTenant);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Tenant context could not be resolved from request and RequireTenant is true.")]
    private static partial void LogTenantRequiredViolation(ILogger logger);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Rejected request for inactive or suspended tenant '{TenantId}'.")]
    private static partial void LogInactiveTenantRejected(ILogger logger, string tenantId);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "Failed to query tenant store for tenant '{TenantId}': {Reason}")]
    private static partial void LogTenantStoreFailure(ILogger logger, string tenantId, string reason);
}
