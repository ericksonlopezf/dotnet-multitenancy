// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.MultiTenancy.AspNetCore;

/// <summary>
/// Endpoint filter enforcing that the active <see cref="IMultiPlaneContext"/> matches one of the allowed <see cref="ExecutionPlane"/> values.
/// </summary>
public sealed class RequireExecutionPlaneFilter : IEndpointFilter
{
    private readonly ExecutionPlane[] _allowedPlanes;

    /// <summary>
    /// Initializes a new instance of the <see cref="RequireExecutionPlaneFilter"/> class.
    /// </summary>
    /// <param name="allowedPlanes">One or more permitted execution planes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="allowedPlanes"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="allowedPlanes"/> is empty or contains <see cref="ExecutionPlane.Unspecified"/>.</exception>
    public RequireExecutionPlaneFilter(params ExecutionPlane[] allowedPlanes)
    {
        ArgumentNullException.ThrowIfNull(allowedPlanes);
        if (allowedPlanes.Length == 0)
        {
            throw new ArgumentException("At least one allowed execution plane must be specified.", nameof(allowedPlanes));
        }

        var copy = new ExecutionPlane[allowedPlanes.Length];
        for (var i = 0; i < allowedPlanes.Length; i++)
        {
            if (allowedPlanes[i] == ExecutionPlane.Unspecified)
            {
                throw new ArgumentException("ExecutionPlane.Unspecified cannot be used as a required plane.", nameof(allowedPlanes));
            }

            copy[i] = allowedPlanes[i];
        }

        _allowedPlanes = copy;
    }

    /// <summary>
    /// Evaluates whether the active <see cref="IMultiPlaneContext"/> is authenticated and matches an allowed <see cref="ExecutionPlane"/>.
    /// </summary>
    /// <param name="context">The endpoint filter invocation context.</param>
    /// <param name="next">The delegate representing the next filter or endpoint handler.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) filter execution.
    /// The result is either the downstream endpoint result or an HTTP 401/403 ProblemDetails result when unauthorized.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="next"/> is <see langword="null"/>.</exception>
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var accessor = context.HttpContext.RequestServices.GetService<IMultiPlaneContextAccessor>();
        var planeContext = accessor?.Current ?? MultiPlaneExecutionContext.Empty;

        if (!planeContext.IsAuthenticated || planeContext.Plane == ExecutionPlane.Unspecified)
        {
            return Results.Problem(
                title: "Unauthorized",
                detail: "Authenticated execution plane context is required to access this resource.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        IReadOnlyList<ExecutionPlane> effectiveAllowedPlanes =
            context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IRequireExecutionPlaneMetadata>()?.AllowedPlanes
            ?? _allowedPlanes;

        for (var i = 0; i < effectiveAllowedPlanes.Count; i++)
        {
            if (planeContext.Plane == effectiveAllowedPlanes[i])
            {
                return await next(context).ConfigureAwait(false);
            }
        }

        return Results.Problem(
            title: "Forbidden",
            detail: $"Active execution plane '{planeContext.Plane}' is not permitted for this endpoint.",
            statusCode: StatusCodes.Status403Forbidden);
    }
}
