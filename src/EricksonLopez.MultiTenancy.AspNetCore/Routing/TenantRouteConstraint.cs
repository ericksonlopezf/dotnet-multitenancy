// Copyright © Erickson Lopez. MIT License.
using System;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace EricksonLopez.MultiTenancy.AspNetCore.Routing;

/// <summary>
/// Provides an ASP.NET Core route constraint that validates whether a route parameter is a valid <see cref="TenantId"/>.
/// </summary>
public sealed class TenantRouteConstraint : IRouteConstraint
{
    /// <summary>
    /// Determines whether the route value identified by <paramref name="routeKey"/> parses into a valid non-empty <see cref="TenantId"/>.
    /// </summary>
    /// <param name="httpContext">The current HTTP context, if available.</param>
    /// <param name="route">The router that this constraint belongs to.</param>
    /// <param name="routeKey">The name of the route parameter to validate.</param>
    /// <param name="values">The route value dictionary containing parameter values.</param>
    /// <param name="routeDirection">Indicates whether routing is matching an incoming request or generating a URL.</param>
    /// <returns><see langword="true"/> if the parameter value is a valid non-empty <see cref="TenantId"/>; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="routeKey"/> or <paramref name="values"/> is <see langword="null"/>.</exception>
    public bool Match(HttpContext? httpContext, IRouter? route, string routeKey, RouteValueDictionary values, RouteDirection routeDirection)
    {
        ArgumentNullException.ThrowIfNull(routeKey);
        ArgumentNullException.ThrowIfNull(values);

        if (!values.TryGetValue(routeKey, out var value) || value is null)
        {
            return false;
        }

        return value switch
        {
            TenantId tenantId => !tenantId.IsEmpty,
            Guid guid => guid != Guid.Empty,
            string str => TenantId.TryCreate(str.AsSpan(), out _),
            _ => TenantId.TryCreate(Convert.ToString(value, CultureInfo.InvariantCulture), out _)
        };
    }
}
