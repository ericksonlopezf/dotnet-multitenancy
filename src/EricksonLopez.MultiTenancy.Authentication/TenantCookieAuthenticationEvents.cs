// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.MultiTenancy.Authentication;

/// <summary>
/// Binds and validates cookie authentication principals against the ambient tenant context.
/// </summary>
/// <remarks>
/// Ensures that cookies issued during sign-in are cryptographically stamped with the active tenant identifier,
/// and rejects cookies presented under an unresolved, deactivated, or mismatched tenant context.
/// </remarks>
/// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
[SuppressMessage("Major Code Smell", "S2326:Unused type parameters should be removed", Justification = "TTenant generic type parameter aligns with strongly-typed multi-tenancy dependency injection patterns.")]
public class TenantCookieAuthenticationEvents<TTenant> : CookieAuthenticationEvents
    where TTenant : class, ITenantInfo
{
    private readonly string _tenantClaimType;
    private readonly bool _requireTenantClaim;

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantCookieAuthenticationEvents{TTenant}"/> class.
    /// </summary>
    /// <param name="tenantClaimType">The claim type used to store the tenant identifier in the cookie (default: <c>tenant_id</c>).</param>
    /// <param name="requireTenantClaim">
    /// If <see langword="true"/>, rejects authenticated principals when the tenant claim or active tenant context is missing (default: <see langword="true"/>).
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="tenantClaimType"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tenantClaimType"/> is empty or whitespace.</exception>
    public TenantCookieAuthenticationEvents(string tenantClaimType = "tenant_id", bool requireTenantClaim = true)
    {
        ArgumentNullException.ThrowIfNull(tenantClaimType);
        if (string.IsNullOrWhiteSpace(tenantClaimType))
        {
            throw new ArgumentException("Tenant claim type cannot be empty or whitespace.", nameof(tenantClaimType));
        }

        _tenantClaimType = tenantClaimType;
        _requireTenantClaim = requireTenantClaim;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The principal carries conflicting tenant claims, belongs to a different tenant than the active context,
    /// or no active tenant context is resolved when a tenant claim is required.
    /// </exception>
    public override Task SigningIn(CookieSigningInContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Principal is null)
        {
            return base.SigningIn(context);
        }

        var currentTenantContext = ResolveTenantContext(context.HttpContext);
        var activeTenant = GetActiveTenant(currentTenantContext);

        if (activeTenant is not null)
        {
            if (!TryReadConsistentTenantClaim(context.Principal, _tenantClaimType, out var existingClaim))
            {
                throw new InvalidOperationException("Cannot issue an authentication cookie for a principal carrying multiple conflicting tenant claims.");
            }

            if (existingClaim is null)
            {
                var targetIdentity = FindFirstAuthenticatedIdentity(context.Principal)
                    ?? context.Principal.Identity as ClaimsIdentity;

                targetIdentity?.AddClaim(new Claim(_tenantClaimType, activeTenant.Id.ToString()));
            }
            else if (!MatchesTenant(existingClaim, activeTenant))
            {
                throw new InvalidOperationException(
                    $"Cannot sign in principal bound to tenant '{existingClaim}' under active tenant '{activeTenant.Id}'.");
            }
        }
        else if (_requireTenantClaim)
        {
            throw new InvalidOperationException("Cannot issue a tenant-bound authentication cookie when no active tenant context is resolved.");
        }

        return base.SigningIn(context);
    }

    /// <summary>
    /// Validates an authenticated cookie principal against the active tenant context and configured tenant claim rules,
    /// rejecting the principal on mismatched, inconsistent, or missing required tenant bindings.
    /// </summary>
    /// <param name="context">The cookie principal validation context.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous principal validation operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public override Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Principal is null || FindFirstAuthenticatedIdentity(context.Principal) is null)
        {
            return base.ValidatePrincipal(context);
        }

        if (!TryReadConsistentTenantClaim(context.Principal, _tenantClaimType, out var principalTenantClaim))
        {
            context.RejectPrincipal();
            return Task.CompletedTask;
        }

        var hasClaim = principalTenantClaim is not null;
        var currentTenantContext = ResolveTenantContext(context.HttpContext);
        var activeTenant = GetActiveTenant(currentTenantContext);

        if (activeTenant is null)
        {
            if (_requireTenantClaim || hasClaim)
            {
                context.RejectPrincipal();
                return Task.CompletedTask;
            }

            return base.ValidatePrincipal(context);
        }

        if (!hasClaim)
        {
            if (_requireTenantClaim)
            {
                context.RejectPrincipal();
                return Task.CompletedTask;
            }

            return base.ValidatePrincipal(context);
        }

        if (!MatchesTenant(principalTenantClaim!, activeTenant))
        {
            context.RejectPrincipal();
            return Task.CompletedTask;
        }

        return base.ValidatePrincipal(context);
    }

    private static ITenantContext? ResolveTenantContext(Microsoft.AspNetCore.Http.HttpContext? httpContext) =>
        httpContext?.RequestServices?.GetService<ITenantContextAccessor>()?.TenantContext
        ?? AmbientTenantContextHolder.Current;

    private static ITenantInfo? GetActiveTenant(ITenantContext? tenantContext) =>
        tenantContext?.Tenant is { IsActive: true } tenant && !tenant.Id.IsEmpty
            ? tenant
            : null;

    private static ClaimsIdentity? FindFirstAuthenticatedIdentity(ClaimsPrincipal principal)
    {
        foreach (var identity in principal.Identities)
        {
            if (identity is { IsAuthenticated: true })
            {
                return identity;
            }
        }

        return null;
    }

    private static bool TryReadConsistentTenantClaim(
        ClaimsPrincipal principal,
        string claimType,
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
                    if (string.Equals(claim.Type, claimType, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(claim.Value))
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

    private static bool MatchesTenant(string claimValue, ITenantInfo activeTenant) =>
        TenantId.TryCreate(claimValue.AsSpan(), out var claimTid)
            ? claimTid == activeTenant.Id
            : (!string.IsNullOrWhiteSpace(activeTenant.Name)
               && string.Equals(claimValue, activeTenant.Name, StringComparison.OrdinalIgnoreCase));
}
