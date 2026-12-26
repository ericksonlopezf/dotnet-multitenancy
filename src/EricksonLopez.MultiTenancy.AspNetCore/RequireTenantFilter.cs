// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Enforces that a valid, active tenant context is present for mapped endpoints.
/// </summary>
public sealed class RequireTenantFilter : IEndpointFilter
{
    /// <summary>
    /// Verifies that an active <see cref="ITenantContext"/> is resolved unless the endpoint carries <see cref="IAllowAnonymousTenantMetadata"/>.
    /// </summary>
    /// <param name="context">The endpoint filter invocation context.</param>
    /// <param name="next">The delegate representing the next filter or endpoint handler.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) filter execution.
    /// The result is either the downstream endpoint result or an HTTP 401 ProblemDetails result when no tenant is resolved.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="next"/> is <see langword="null"/>.</exception>
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymousTenantMetadata>() is not null)
        {
            return await next(context).ConfigureAwait(false);
        }

        var tenantContext = context.HttpContext.RequestServices.GetService<ITenantContext>();
        if (tenantContext is null || !tenantContext.IsResolved)
        {
            return Results.Problem(
                title: "Tenant Required",
                detail: "A valid tenant identifier is required to access this resource.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        return await next(context).ConfigureAwait(false);
    }
}
