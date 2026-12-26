// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.AspNetCore;

/// <summary>
/// Hardened zero-trust middleware that scrubs untrusted client tenant/company/plane headers across HTTP, gRPC, and SignalR transports,
/// binds cryptographically verified principal claims to <see cref="IMultiPlaneContextAccessor"/>, validates <see cref="ExecutionPlane"/>
/// anti-contamination invariants, and guards branch sub-scope selection against cross-company spoofing.
/// </summary>
public sealed partial class MultiPlaneContextMiddleware
{
    private const string _problemJsonContentType = "application/problem+json";
    private const string _verifiedTenantItemKey = "TenantId";
    private const string _verifiedCompanyItemKey = "CompanyId";
    private const string _validatedBranchItemKey = "ValidatedBranchId";

    private readonly RequestDelegate _next;
    private readonly ILogger<MultiPlaneContextMiddleware> _logger;
    private readonly MultiPlaneAspNetCoreOptions _options;
    private readonly MultiPlaneValidationOptions _validationOptions;

    /// <summary>
    /// Constructs the middleware and derives <see cref="MultiPlaneValidationOptions"/> with bootstrap-plane background enforcement enabled.
    /// </summary>
    /// <param name="next">Downstream ASP.NET Core request delegate.</param>
    /// <param name="logger">Structured logger for header-scrubbing and validation-rejection telemetry.</param>
    /// <param name="options">Optional configuration; defaults to <see cref="MultiPlaneAspNetCoreOptions"/> when <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="next"/> or <paramref name="logger"/> is <see langword="null"/>.</exception>
    public MultiPlaneContextMiddleware(
        RequestDelegate next,
        ILogger<MultiPlaneContextMiddleware> logger,
        IOptions<MultiPlaneAspNetCoreOptions>? options = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options?.Value ?? new MultiPlaneAspNetCoreOptions();
        _validationOptions = new MultiPlaneValidationOptions
        {
            RequireCompanyInTenantPlane = _options.RequireCompanyInTenantPlane,
            RequireCompanyInM2MPlane = _options.RequireCompanyInM2MPlane,
            RequireBackgroundForBootstrapPlane = true
        };
    }

    /// <summary>
    /// Executes multi-plane header scrubbing, verified claim extraction, and fail-closed boundary validation.
    /// </summary>
    /// <param name="context">The active HTTP context.</param>
    /// <param name="accessor">The ambient multi-plane context accessor.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous pipeline operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="accessor"/> is <see langword="null"/>.</exception>
    public async Task InvokeAsync(
        HttpContext context,
        IMultiPlaneContextAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accessor);

        ScrubUntrustedTransportState(context);

        if (!string.IsNullOrWhiteSpace(_options.BranchHeaderName)
            && context.Request.Headers.TryGetValue(_options.BranchHeaderName, out var branchHeaderValues)
            && branchHeaderValues.Count > 1)
        {
            await WriteProblemResponseAsync(
                context,
                StatusCodes.Status400BadRequest,
                "Bad Request",
                $"Multiple '{_options.BranchHeaderName}' headers are not permitted.",
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        var endpoint = context.GetEndpoint();
        var planeRequirement = endpoint?.Metadata.GetMetadata<IRequireExecutionPlaneMetadata>();
        var allowAnonymousTenant = endpoint?.Metadata.GetMetadata<IAllowAnonymousTenantMetadata>() is not null;

        if (!HasAuthenticatedIdentity(context.User))
        {
            if (planeRequirement is not null)
            {
                await WriteProblemResponseAsync(
                    context,
                    StatusCodes.Status401Unauthorized,
                    "Unauthorized",
                    "Authentication is required to access this execution plane.",
                    context.RequestAborted).ConfigureAwait(false);
                return;
            }

            var unauthContext = MultiPlaneExecutionContext.Unauthenticated(context.TraceIdentifier);
            using (accessor.BeginScope(unauthContext))
            {
                await _next(context).ConfigureAwait(false);
            }

            return;
        }

        var user = context.User!;

        if (ContainsBootstrapPlaneClaim(user, _options.PlaneClaimType))
        {
            LogPlaneValidationFailure(_logger, ExecutionPlane.Bootstrap.ToString(), MultiPlaneErrors.BootstrapNetworkProhibited.Code);
            await WriteProblemResponseAsync(
                context,
                StatusCodes.Status403Forbidden,
                "Forbidden",
                MultiPlaneErrors.BootstrapNetworkProhibited.Description,
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        TryReadSingleClaim(user, _options.PlaneClaimType, null, null, out var rawPlane, out var planeConflict);
        if (planeConflict && _options.RejectInvalidPlaneOnAuthenticatedRequests)
        {
            LogInvalidPlaneClaim(_logger, "conflicting-plane-claims");
            await WriteProblemResponseAsync(
                context,
                StatusCodes.Status403Forbidden,
                "Forbidden",
                "Authenticated principal carries multiple conflicting execution plane claims.",
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        var hasExplicitPlaneClaim = !planeConflict && !string.IsNullOrWhiteSpace(rawPlane);
        var plane = ExecutionPlane.Unspecified;
        if (hasExplicitPlaneClaim && !ExecutionPlaneExtensions.TryParseWireCode(rawPlane, out plane))
        {
            if (_options.RejectInvalidPlaneOnAuthenticatedRequests && !allowAnonymousTenant)
            {
                LogInvalidPlaneClaim(_logger, rawPlane!);
                await WriteProblemResponseAsync(
                    context,
                    StatusCodes.Status403Forbidden,
                    "Forbidden",
                    $"Unrecognized execution plane claim '{rawPlane}'.",
                    context.RequestAborted).ConfigureAwait(false);
                return;
            }
        }

        TryReadSingleClaim(user, _options.TenantClaimType, "tid", null, out var rawTenant, out var tenantConflict);
        TryReadSingleClaim(user, _options.CompanyClaimType, "cid", "org_id", out var rawCompany, out var companyConflict);
        TryReadSingleClaim(user, _options.ServicePrincipalClaimType, "service_principal_id", null, out var rawSp, out var spConflict);
        TryReadSingleClaim(user, _options.BranchClaimType, "bid", null, out var rawBranch, out var branchConflict);

        if ((tenantConflict || companyConflict || spConflict || branchConflict) && _options.RejectInvalidPlaneOnAuthenticatedRequests)
        {
            LogPlaneValidationFailure(_logger, plane.ToString(), "MultiPlane.ConflictingClaims");
            await WriteProblemResponseAsync(
                context,
                StatusCodes.Status403Forbidden,
                "Forbidden",
                "Authenticated principal carries multiple conflicting tenant, company, branch, or service principal claims.",
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        var hasAnyScopeClaim = rawTenant is not null || tenantConflict || rawCompany is not null || companyConflict || rawSp is not null || spConflict;
        if (plane == ExecutionPlane.Control && hasAnyScopeClaim)
        {
            if (_options.RejectInvalidPlaneOnAuthenticatedRequests)
            {
                LogPlaneValidationFailure(_logger, plane.ToString(), MultiPlaneErrors.ControlPlaneContaminated.Code);
                await WriteProblemResponseAsync(
                    context,
                    StatusCodes.Status403Forbidden,
                    "Forbidden",
                    MultiPlaneErrors.ControlPlaneContaminated.Description,
                    context.RequestAborted).ConfigureAwait(false);
                return;
            }

            plane = ExecutionPlane.Unspecified;
        }

        var tenantGuid = !tenantConflict ? ParseNonEmptyGuid(rawTenant) : null;
        var tenantId = tenantGuid.HasValue ? new TenantId(tenantGuid.Value) : TenantId.Empty;
        var companyGuid = !companyConflict ? ParseNonEmptyGuid(rawCompany) : null;
        var spGuid = !spConflict ? ParseNonEmptyGuid(rawSp) : null;

        if (!hasExplicitPlaneClaim && !planeConflict)
        {
            if (spGuid.HasValue)
            {
                plane = ExecutionPlane.M2M;
            }
            else if (!tenantId.IsEmpty)
            {
                plane = ExecutionPlane.Tenant;
            }
        }

        var userGuid = plane == ExecutionPlane.M2M
            ? null
            : TryReadUserGuid(user);

        var pinnedBranchGuid = !branchConflict ? ParseNonEmptyGuid(rawBranch) : null;
        var effectiveBranchGuid = pinnedBranchGuid;

        if (plane == ExecutionPlane.Tenant
            && !tenantId.IsEmpty
            && !string.IsNullOrWhiteSpace(_options.BranchHeaderName)
            && context.Request.Headers.TryGetValue(_options.BranchHeaderName, out var rawBranchHeader)
            && rawBranchHeader.Count == 1)
        {
            var branchHeaderText = rawBranchHeader[0];
            if (!string.IsNullOrWhiteSpace(branchHeaderText)
                && Guid.TryParse(branchHeaderText.AsSpan().Trim(), out var requestedBranchGuid)
                && requestedBranchGuid != Guid.Empty)
            {
                if (pinnedBranchGuid.HasValue)
                {
                    if (pinnedBranchGuid.Value == requestedBranchGuid)
                    {
                        effectiveBranchGuid = requestedBranchGuid;
                    }
                    else
                    {
                        LogPinnedBranchMismatch(_logger, requestedBranchGuid, pinnedBranchGuid.Value);
                        if (_options.RejectMismatchedPinnedBranchHeader)
                        {
                            await WriteProblemResponseAsync(
                                context,
                                StatusCodes.Status403Forbidden,
                                "Forbidden",
                                "Requested branch header conflicts with the token-pinned branch scope.",
                                context.RequestAborted).ConfigureAwait(false);
                            return;
                        }
                    }
                }
                else
                {
                    var branchValidator = context.RequestServices?.GetService<IBranchScopeValidator>();
                    if (branchValidator is not null)
                    {
                        var isAuthorized = await branchValidator
                            .IsBranchAuthorizedAsync(tenantId, companyGuid, requestedBranchGuid, context.RequestAborted)
                            .ConfigureAwait(false);

                        if (isAuthorized)
                        {
                            effectiveBranchGuid = requestedBranchGuid;
                        }
                        else
                        {
                            LogUnauthorizedBranchHeader(_logger, requestedBranchGuid, tenantId.Value, companyGuid);
                        }
                    }
                }
            }
        }

        if (_options.ValidateTenantActiveInStore && !tenantId.IsEmpty)
        {
            var tenantStore = context.RequestServices?.GetService<ITenantStore>();
            if (tenantStore is not null)
            {
                var storeResult = await tenantStore.GetTenantAsync(tenantId, context.RequestAborted).ConfigureAwait(false);
                if (storeResult.IsFailure)
                {
                    if (storeResult.Error.Type == ErrorType.Failure)
                    {
                        await WriteProblemResponseAsync(
                            context,
                            StatusCodes.Status503ServiceUnavailable,
                            "Service Unavailable",
                            storeResult.Error.Description,
                            context.RequestAborted).ConfigureAwait(false);
                        return;
                    }

                    LogInactiveOrMissingTenant(_logger, tenantId.Value);
                    await WriteProblemResponseAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        "Forbidden",
                        storeResult.Error.Description,
                        context.RequestAborted).ConfigureAwait(false);
                    return;
                }

                if (storeResult.Value is null || !storeResult.Value.IsActive)
                {
                    LogInactiveOrMissingTenant(_logger, tenantId.Value);
                    await WriteProblemResponseAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        "Forbidden",
                        TenantErrors.Inactive(tenantId).Description,
                        context.RequestAborted).ConfigureAwait(false);
                    return;
                }
            }
        }

        var multiPlaneContext = new MultiPlaneExecutionContext(
            plane: plane,
            tenantId: tenantId,
            companyId: companyGuid,
            branchId: effectiveBranchGuid,
            userId: userGuid,
            servicePrincipalId: spGuid,
            correlationId: context.TraceIdentifier,
            isAuthenticated: true,
            isBackgroundExecution: false);

        var validationResult = MultiPlaneContextValidator.Validate(multiPlaneContext, _validationOptions);
        if (validationResult.IsFailure)
        {
            if (plane != ExecutionPlane.Unspecified)
            {
                if (plane == ExecutionPlane.Bootstrap
                    || (_options.RejectInvalidPlaneOnAuthenticatedRequests
                        && (!allowAnonymousTenant || plane == ExecutionPlane.Control || plane == ExecutionPlane.M2M)))
                {
                    LogPlaneValidationFailure(_logger, plane.ToString(), validationResult.Error.Code);
                    await WriteProblemResponseAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        "Forbidden",
                        validationResult.Error.Description,
                        context.RequestAborted).ConfigureAwait(false);
                    return;
                }

                multiPlaneContext = MultiPlaneExecutionContext.Unauthenticated(context.TraceIdentifier);
            }
            else if (!tenantId.IsEmpty || companyGuid.HasValue || effectiveBranchGuid.HasValue || spGuid.HasValue)
            {
                if (_options.RejectInvalidPlaneOnAuthenticatedRequests && !allowAnonymousTenant)
                {
                    LogPlaneValidationFailure(_logger, plane.ToString(), validationResult.Error.Code);
                    await WriteProblemResponseAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        "Forbidden",
                        validationResult.Error.Description,
                        context.RequestAborted).ConfigureAwait(false);
                    return;
                }

                multiPlaneContext = MultiPlaneExecutionContext.Unauthenticated(context.TraceIdentifier);
            }
        }

        if (planeRequirement is not null)
        {
            if (!multiPlaneContext.IsAuthenticated || !IsPlaneAllowed(multiPlaneContext.Plane, planeRequirement.AllowedPlanes))
            {
                LogEndpointPlaneForbidden(_logger, multiPlaneContext.Plane.ToString());
                await WriteProblemResponseAsync(
                    context,
                    StatusCodes.Status403Forbidden,
                    "Forbidden",
                    $"Active execution plane '{multiPlaneContext.Plane}' is not authorized to invoke this endpoint.",
                    context.RequestAborted).ConfigureAwait(false);
                return;
            }
        }

        if (!multiPlaneContext.TenantId.IsEmpty)
        {
            context.Items[_verifiedTenantItemKey] = multiPlaneContext.TenantId.Value;
        }

        if (multiPlaneContext.CompanyId.HasValue)
        {
            context.Items[_verifiedCompanyItemKey] = multiPlaneContext.CompanyId.Value;
        }

        if (multiPlaneContext.BranchId.HasValue)
        {
            context.Items[_validatedBranchItemKey] = multiPlaneContext.BranchId.Value;
        }

        using (accessor.BeginScope(multiPlaneContext))
        {
            await _next(context).ConfigureAwait(false);
        }
    }

    private void ScrubUntrustedTransportState(HttpContext context)
    {
        if (_options.UntrustedHeadersToStrip is not null)
        {
            for (var i = 0; i < _options.UntrustedHeadersToStrip.Count; i++)
            {
                var header = _options.UntrustedHeadersToStrip[i];
                if (!string.IsNullOrWhiteSpace(header))
                {
                    context.Request.Headers.Remove(header);
                }
            }
        }

        context.Items.Remove(_verifiedTenantItemKey);
        context.Items.Remove(_verifiedCompanyItemKey);
        context.Items.Remove(_validatedBranchItemKey);
    }

    private static bool IsPlaneAllowed(ExecutionPlane actual, IReadOnlyList<ExecutionPlane> allowed)
    {
        for (var i = 0; i < allowed.Count; i++)
        {
            if (allowed[i] == actual)
            {
                return true;
            }
        }

        return false;
    }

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

    private static bool ContainsBootstrapPlaneClaim(ClaimsPrincipal principal, string? planeClaimType)
    {
        if (string.IsNullOrWhiteSpace(planeClaimType))
        {
            return false;
        }

        foreach (var identity in principal.Identities)
        {
            if (identity is not { IsAuthenticated: true })
            {
                continue;
            }

            foreach (var claim in identity.Claims)
            {
                if (string.Equals(claim.Type, planeClaimType, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(claim.Value)
                    && ExecutionPlaneExtensions.TryParseWireCode(claim.Value.Trim(), out var parsed)
                    && parsed == ExecutionPlane.Bootstrap)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryReadSingleClaim(
        ClaimsPrincipal principal,
        string? primaryType,
        string? fallbackType1,
        string? fallbackType2,
        out string? value,
        out bool hasConflict)
    {
        value = null;
        hasConflict = false;
        var hasFirstGuid = false;
        var firstGuid = Guid.Empty;

        foreach (var identity in principal.Identities)
        {
            if (identity is not { IsAuthenticated: true })
            {
                continue;
            }

            foreach (var claim in identity.Claims)
            {
                if (!MatchesClaimType(claim.Type, primaryType, fallbackType1, fallbackType2)
                    || string.IsNullOrWhiteSpace(claim.Value))
                {
                    continue;
                }

                var trimmed = claim.Value.Trim();
                if (value is null)
                {
                    value = trimmed;
                    hasFirstGuid = Guid.TryParse(trimmed.AsSpan(), out firstGuid);
                    continue;
                }

                if (hasFirstGuid && Guid.TryParse(trimmed.AsSpan(), out var candidateGuid))
                {
                    if (candidateGuid != firstGuid)
                    {
                        value = null;
                        hasConflict = true;
                        return false;
                    }
                }
                else if (!string.Equals(value, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    value = null;
                    hasConflict = true;
                    return false;
                }
            }
        }

        return value is not null;
    }

    private static bool MatchesClaimType(string actual, string? primary, string? fallback1, string? fallback2) =>
        (!string.IsNullOrWhiteSpace(primary) && string.Equals(actual, primary, StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrWhiteSpace(fallback1) && string.Equals(actual, fallback1, StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrWhiteSpace(fallback2) && string.Equals(actual, fallback2, StringComparison.OrdinalIgnoreCase));

    private static Guid? ParseNonEmptyGuid(string? raw) =>
        raw is not null && Guid.TryParse(raw.AsSpan(), out var parsed) && parsed != Guid.Empty
            ? parsed
            : null;

    private static Guid? TryReadUserGuid(ClaimsPrincipal principal)
    {
        if (TryReadSingleClaim(principal, ClaimTypes.NameIdentifier, "sub", null, out var rawUser, out var conflict) && !conflict)
        {
            return ParseNonEmptyGuid(rawUser);
        }

        return null;
    }

    private static Task WriteProblemResponseAsync(
        HttpContext context,
        int statusCode,
        string title,
        string detail,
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
            writer.WriteEndObject();
        }

        return context.Response.Body.WriteAsync(buffer.WrittenMemory, cancellationToken).AsTask();
    }

    [LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "Rejected authenticated request with unrecognized execution plane claim '{RawPlane}'.")]
    private static partial void LogInvalidPlaneClaim(ILogger logger, string rawPlane);

    [LoggerMessage(EventId = 11, Level = LogLevel.Warning, Message = "Rejected branch header '{RequestedBranchId}' because token is pinned to branch '{PinnedBranchId}'.")]
    private static partial void LogPinnedBranchMismatch(ILogger logger, Guid requestedBranchId, Guid pinnedBranchId);

    [LoggerMessage(EventId = 12, Level = LogLevel.Warning, Message = "Ignored unauthorized branch header '{RequestedBranchId}' for tenant '{TenantId}' and company '{CompanyId}'.")]
    private static partial void LogUnauthorizedBranchHeader(ILogger logger, Guid requestedBranchId, Guid tenantId, Guid? companyId);

    [LoggerMessage(EventId = 13, Level = LogLevel.Warning, Message = "Rejected request on plane '{Plane}' due to topological invariant violation '{ErrorCode}'.")]
    private static partial void LogPlaneValidationFailure(ILogger logger, string plane, string errorCode);

    [LoggerMessage(EventId = 14, Level = LogLevel.Warning, Message = "Blocked access to plane-restricted endpoint from active plane '{Plane}'.")]
    private static partial void LogEndpointPlaneForbidden(ILogger logger, string plane);

    [LoggerMessage(EventId = 15, Level = LogLevel.Warning, Message = "Rejected multi-plane request for inactive or missing tenant '{TenantId}'.")]
    private static partial void LogInactiveOrMissingTenant(ILogger logger, Guid tenantId);
}
