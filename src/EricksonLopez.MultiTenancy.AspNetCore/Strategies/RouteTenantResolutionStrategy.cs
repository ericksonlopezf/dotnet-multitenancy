// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;

namespace EricksonLopez.MultiTenancy.AspNetCore.Strategies;

/// <summary>
/// Resolves the tenant identifier from request route values.
/// </summary>
public sealed class RouteTenantResolutionStrategy : ITenantResolutionStrategy
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly string _routeParameterName;

    /// <inheritdoc />
    public string StrategyName => "Route";

    /// <inheritdoc />
    public TenantResolutionSource Source => TenantResolutionSource.Route;

    /// <summary>
    /// Initializes a new instance of the <see cref="RouteTenantResolutionStrategy"/> class.
    /// </summary>
    /// <param name="httpContextAccessor">The HTTP context accessor.</param>
    /// <param name="routeParameterName">The route parameter name used to extract the tenant identifier (default: <c>tenantId</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpContextAccessor"/> is <see langword="null"/>.</exception>
    public RouteTenantResolutionStrategy(IHttpContextAccessor httpContextAccessor, string routeParameterName = "tenantId")
    {
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _routeParameterName = string.IsNullOrWhiteSpace(routeParameterName) ? "tenantId" : routeParameterName;
    }

    /// <inheritdoc />
    public ValueTask<Result<TenantId>> ResolveTenantIdAsync(CancellationToken cancellationToken = default)
    {
        if (_httpContextAccessor.HttpContext is { } context &&
            context.Request.RouteValues.TryGetValue(_routeParameterName, out var routeValue))
        {
            switch (routeValue)
            {
                case TenantId directTenantId:
                    return !directTenantId.IsEmpty
                        ? ValueTask.FromResult(Result<TenantId>.Success(directTenantId))
                        : ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.InvalidId("00000000-0000-0000-0000-000000000000")));

                case Guid directGuid:
                    return TenantId.TryCreate(directGuid, out var guidTenantId)
                        ? ValueTask.FromResult(Result<TenantId>.Success(guidTenantId))
                        : ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.InvalidId("00000000-0000-0000-0000-000000000000")));

                case string stringValue:
                    if (TenantId.TryCreate(stringValue.AsSpan(), out var tenantId))
                    {
                        return ValueTask.FromResult(Result<TenantId>.Success(tenantId));
                    }

                    if (!string.IsNullOrWhiteSpace(stringValue))
                    {
                        return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.InvalidId(stringValue)));
                    }

                    break;
            }
        }

        return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, $"Route parameter '{_routeParameterName}' is missing or invalid.")));
    }
}
