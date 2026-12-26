// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using Dapper;

namespace EricksonLopez.MultiTenancy.Dapper;

/// <summary>
/// Provides extension methods for appending multi-tenant parameters to Dapper queries.
/// </summary>
/// <remarks>
/// These helpers bind strongly-typed parameters via <see cref="DynamicParameters.Add(string, object?, System.Data.DbType?, System.Data.ParameterDirection?, int?, byte?, byte?)"/>
/// without runtime reflection. When publishing with Native AOT (<c>PublishAot=true</c>), avoid passing unannotated anonymous or POCO template objects
/// directly to <see cref="DynamicParameters(object)"/> unless paired with <c>Dapper.AOT</c>.
/// </remarks>
public static class TenantDapperExtensions
{
    /// <summary>
    /// Appends the current tenant identifier to a <see cref="DynamicParameters"/> collection.
    /// </summary>
    /// <param name="parameters">The dynamic parameters collection to which the tenant identifier is added.</param>
    /// <param name="tenantContext">The resolved tenant context containing the tenant identifier.</param>
    /// <param name="parameterName">The SQL parameter name (default: <c>TenantId</c>).</param>
    /// <returns>The specified dynamic parameters collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parameterName"/> is <see langword="null"/>, whitespace, or contains only prefix sigils.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in <paramref name="tenantContext"/>.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant in <paramref name="tenantContext"/> is inactive or suspended.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="parameters"/> already contains a case-variant or snake_case colliding tenant parameter.</exception>
    public static DynamicParameters WithTenant(
        this DynamicParameters parameters,
        ITenantContext tenantContext,
        string parameterName = "TenantId")
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(tenantContext);
        var cleanParamName = DapperParameterGuard.ValidateParameterName(parameterName, nameof(parameterName));

        var tenantGuid = tenantContext.RequiredTenant.Id.Value;
        DapperParameterGuard.AddOrOverwriteExact(parameters, cleanParamName, tenantGuid, reservedSnakeAlias: "tenant_id");
        return parameters;
    }

    /// <summary>
    /// Creates a new <see cref="DynamicParameters"/> instance containing the current tenant identifier.
    /// </summary>
    /// <param name="tenantContext">The resolved tenant context containing the tenant identifier.</param>
    /// <param name="parameterName">The SQL parameter name (default: <c>TenantId</c>).</param>
    /// <returns>A new <see cref="DynamicParameters"/> instance initialized with the tenant identifier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parameterName"/> is <see langword="null"/>, whitespace, or contains only prefix sigils.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in the current context.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant in <paramref name="tenantContext"/> is inactive or suspended.</exception>
    public static DynamicParameters CreateTenantParameters(
        this ITenantContext tenantContext,
        string parameterName = "TenantId")
    {
        ArgumentNullException.ThrowIfNull(tenantContext);
        var cleanParamName = DapperParameterGuard.ValidateParameterName(parameterName, nameof(parameterName));

        var parameters = new DynamicParameters();
        return parameters.WithTenant(tenantContext, cleanParamName);
    }
}
