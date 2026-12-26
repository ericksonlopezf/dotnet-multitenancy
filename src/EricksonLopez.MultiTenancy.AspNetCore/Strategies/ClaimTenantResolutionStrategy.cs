// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.AspNetCore.Strategies;

/// <summary>
/// Resolves the tenant identifier from authenticated user claims.
/// </summary>
public sealed class ClaimTenantResolutionStrategy : ITenantResolutionStrategy
{
    private const string _microsoftTenantIdClaimType = "http://schemas.microsoft.com/identity/claims/tenantid";

    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly string _claimType;

    /// <inheritdoc />
    public string StrategyName => "Claims";

    /// <inheritdoc />
    public TenantResolutionSource Source => TenantResolutionSource.JwtClaim;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClaimTenantResolutionStrategy"/> class.
    /// </summary>
    /// <param name="httpContextAccessor">The HTTP context accessor.</param>
    /// <param name="claimType">The claim type representing the tenant identifier (default: <c>tenant_id</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpContextAccessor"/> is <see langword="null"/>.</exception>
    public ClaimTenantResolutionStrategy(IHttpContextAccessor httpContextAccessor, string claimType = "tenant_id")
    {
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _claimType = string.IsNullOrWhiteSpace(claimType) ? "tenant_id" : claimType;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ClaimTenantResolutionStrategy"/> class using configured middleware options.
    /// </summary>
    /// <param name="httpContextAccessor">The HTTP context accessor.</param>
    /// <param name="options">Optional tenant resolution middleware options providing <see cref="TenantResolutionMiddlewareOptions.TenantClaimType"/>.</param>
    /// <param name="claimType">An optional explicit claim type override.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpContextAccessor"/> is <see langword="null"/>.</exception>
    [ActivatorUtilitiesConstructor]
    public ClaimTenantResolutionStrategy(
        IHttpContextAccessor httpContextAccessor,
        IOptions<TenantResolutionMiddlewareOptions>? options,
        string? claimType = null)
    {
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        if (!string.IsNullOrWhiteSpace(claimType))
        {
            _claimType = claimType;
        }
        else if (!string.IsNullOrWhiteSpace(options?.Value?.TenantClaimType))
        {
            _claimType = options.Value.TenantClaimType;
        }
        else
        {
            _claimType = "tenant_id";
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<TenantId>> ResolveTenantIdAsync(CancellationToken cancellationToken = default)
    {
        var user = _httpContextAccessor.HttpContext?.User;
        if (user is not null)
        {
            var hasAuthenticatedIdentity = false;
            string? resolvedRaw = null;
            var resolvedTid = TenantId.Empty;

            foreach (var identity in user.Identities)
            {
                if (identity is { IsAuthenticated: true })
                {
                    hasAuthenticatedIdentity = true;

                    foreach (var claim in identity.Claims)
                    {
                        if (IsSupportedTenantClaimType(claim.Type) && !string.IsNullOrWhiteSpace(claim.Value))
                        {
                            var trimmed = claim.Value.Trim();
                            if (resolvedRaw is null)
                            {
                                resolvedRaw = trimmed;
                                _ = TenantId.TryCreate(trimmed.AsSpan(), out resolvedTid);
                            }
                            else if (!resolvedTid.IsEmpty && TenantId.TryCreate(trimmed.AsSpan(), out var candidateTid))
                            {
                                if (candidateTid != resolvedTid)
                                {
                                    return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.InvalidId("Multiple conflicting tenant claims detected.")));
                                }
                            }
                            else if (!string.Equals(resolvedRaw, trimmed, StringComparison.OrdinalIgnoreCase))
                            {
                                return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.InvalidId("Multiple conflicting tenant claims detected.")));
                            }
                        }
                    }
                }
            }

            if (hasAuthenticatedIdentity && resolvedRaw is not null)
            {
                if (!resolvedTid.IsEmpty)
                {
                    return ValueTask.FromResult(Result<TenantId>.Success(resolvedTid));
                }

                return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.InvalidId(resolvedRaw)));
            }
        }

        return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, "User is not authenticated or tenant claim is missing.")));
    }

    private bool IsSupportedTenantClaimType(string claimType) =>
        string.Equals(claimType, _claimType, StringComparison.OrdinalIgnoreCase)
        || string.Equals(claimType, "tid", StringComparison.OrdinalIgnoreCase)
        || string.Equals(claimType, "tenant", StringComparison.OrdinalIgnoreCase)
        || string.Equals(claimType, _microsoftTenantIdClaimType, StringComparison.OrdinalIgnoreCase);
}
