// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Text.RegularExpressions;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Represents the validated, wire-encoded PostgreSQL GUC parameter values for a multi-plane Row Level Security (RLS) session or batch.
/// </summary>
/// <remarks>
/// An uninitialized <see langword="default"/>(<see cref="MultiPlaneRlsWireContext"/>) instance contains <see langword="null"/>
/// string properties. Always obtain validated instances through <see cref="Resolve"/>.
/// </remarks>
/// <param name="Plane">The wire code for <c>app.current_plane</c> (<c>CONTROL</c>, <c>TENANT</c>, <c>M2M</c>, <c>BOOTSTRAP</c>, or empty).</param>
/// <param name="TenantId">The formatted tenant UUID (<c>D</c> format) or empty string.</param>
/// <param name="CompanyId">The formatted company UUID (<c>D</c> format) or empty string.</param>
/// <param name="UserId">The formatted user UUID (<c>D</c> format) or empty string.</param>
/// <param name="ServicePrincipalId">The formatted M2M service principal UUID (<c>D</c> format) or empty string.</param>
public readonly partial record struct MultiPlaneRlsWireContext(
    string Plane,
    string TenantId,
    string CompanyId,
    string UserId,
    string ServicePrincipalId)
{
    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)+$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SafeIdentifierRegex();

    internal static readonly PostgreSqlMultiPlaneRlsOptions _defaultOptions = new();

    /// <summary>
    /// Validates session variable names and resolves fail-closed multi-plane wire strings from <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The active multi-plane execution context, or <see langword="null"/> for unauthenticated queries.</param>
    /// <param name="explicitTenantId">An optional explicit tenant UUID override.</param>
    /// <param name="explicitCompanyId">An optional explicit company UUID override.</param>
    /// <param name="options">Optional GUC variable names, holding requirements, and timeout configuration.</param>
    /// <returns>The validated <see cref="MultiPlaneRlsWireContext"/> ready for <c>set_config(..., true)</c> binding.</returns>
    /// <exception cref="ArgumentException">One or more configured GUC variable names in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> isolation invariants configured in <paramref name="options"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    public static MultiPlaneRlsWireContext Resolve(
        IMultiPlaneContext? context,
        Guid? explicitTenantId = null,
        Guid? explicitCompanyId = null,
        PostgreSqlMultiPlaneRlsOptions? options = null)
    {
        var opts = options ?? _defaultOptions;
        ValidateIdentifier(opts.PlaneSessionVariable, nameof(opts.PlaneSessionVariable));
        ValidateIdentifier(opts.TenantSessionVariable, nameof(opts.TenantSessionVariable));
        ValidateIdentifier(opts.CompanySessionVariable, nameof(opts.CompanySessionVariable));
        ValidateIdentifier(opts.UserSessionVariable, nameof(opts.UserSessionVariable));
        ValidateIdentifier(opts.ServicePrincipalSessionVariable, nameof(opts.ServicePrincipalSessionVariable));

        var resolvedTenantGuid = explicitTenantId.HasValue && explicitTenantId.Value != Guid.Empty
            ? explicitTenantId
            : (context is { HasTenantContext: true } ? context.TenantId.Value : (Guid?)null);

        var resolvedCompanyGuid = explicitCompanyId.HasValue && explicitCompanyId.Value != Guid.Empty
            ? explicitCompanyId
            : (context is { HasCompanyContext: true } ? context.CompanyId : null);

        var resolvedUserGuid = context?.UserId is { } uid && uid != Guid.Empty ? uid : (Guid?)null;
        var resolvedSpGuid = context?.ServicePrincipalId is { } spid && spid != Guid.Empty ? spid : (Guid?)null;

        var plane = context?.Plane ?? ExecutionPlane.Unspecified;
        if (plane == ExecutionPlane.Unspecified)
        {
            if (opts.FailClosedOnUnspecifiedPlane)
            {
                throw new InvalidOperationException(
                    "Fail-closed RLS gate: ExecutionPlane is Unspecified and FailClosedOnUnspecifiedPlane is enabled.");
            }

            if (resolvedTenantGuid.HasValue || resolvedCompanyGuid.HasValue)
            {
                plane = resolvedSpGuid.HasValue ? ExecutionPlane.M2M : ExecutionPlane.Tenant;
            }
        }

        switch (plane)
        {
            case ExecutionPlane.Control:
                if (opts.RejectContaminatedControlPlane
                    && (resolvedTenantGuid.HasValue || resolvedCompanyGuid.HasValue || resolvedSpGuid.HasValue))
                {
                    throw new InvalidOperationException(
                        "Fail-closed RLS gate: Control plane execution context must not carry TenantId, CompanyId, or ServicePrincipalId.");
                }

                return new MultiPlaneRlsWireContext(
                    Plane: "CONTROL",
                    TenantId: string.Empty,
                    CompanyId: string.Empty,
                    UserId: resolvedUserGuid?.ToString("D") ?? string.Empty,
                    ServicePrincipalId: string.Empty);

            case ExecutionPlane.Bootstrap:
                if (resolvedTenantGuid.HasValue || resolvedCompanyGuid.HasValue || resolvedUserGuid.HasValue || resolvedSpGuid.HasValue)
                {
                    throw new InvalidOperationException(
                        "Fail-closed RLS gate: Bootstrap plane execution context must not carry TenantId, CompanyId, UserId, or ServicePrincipalId.");
                }

                if (context is { IsBackgroundExecution: false })
                {
                    throw new InvalidOperationException(
                        "Fail-closed RLS gate: Bootstrap plane execution context requires IsBackgroundExecution = true and is prohibited on interactive or network request transports.");
                }

                return new MultiPlaneRlsWireContext(
                    Plane: "BOOTSTRAP",
                    TenantId: string.Empty,
                    CompanyId: string.Empty,
                    UserId: string.Empty,
                    ServicePrincipalId: string.Empty);

            case ExecutionPlane.M2M:
                if (resolvedUserGuid.HasValue)
                {
                    throw new InvalidOperationException(
                        "Fail-closed RLS gate: M2M execution context must not carry a human UserId.");
                }

                if (!resolvedTenantGuid.HasValue
                    || !resolvedSpGuid.HasValue
                    || (opts.RequireCompanyInM2MPlane && !resolvedCompanyGuid.HasValue))
                {
                    throw new InvalidOperationException(
                        opts.RequireCompanyInM2MPlane
                            ? "Fail-closed RLS gate: M2M execution context requires non-empty TenantId, CompanyId, and ServicePrincipalId."
                            : "Fail-closed RLS gate: M2M execution context requires non-empty TenantId and ServicePrincipalId.");
                }

                return new MultiPlaneRlsWireContext(
                    Plane: "M2M",
                    TenantId: resolvedTenantGuid.Value.ToString("D"),
                    CompanyId: resolvedCompanyGuid?.ToString("D") ?? string.Empty,
                    UserId: string.Empty,
                    ServicePrincipalId: resolvedSpGuid.Value.ToString("D"));

            case ExecutionPlane.Tenant:
                if (resolvedSpGuid.HasValue)
                {
                    throw new InvalidOperationException(
                        "Fail-closed RLS gate: Tenant plane execution context cannot carry a machine-to-machine ServicePrincipalId.");
                }

                if (opts.RequireTenantInTenantPlane && !resolvedTenantGuid.HasValue)
                {
                    throw new InvalidOperationException(
                        "Fail-closed RLS gate: Tenant plane execution context requires a non-empty TenantId.");
                }

                if (opts.RequireCompanyInTenantPlane && !resolvedCompanyGuid.HasValue)
                {
                    throw new InvalidOperationException(
                        "Fail-closed RLS gate: Holding isolation policy requires a non-empty CompanyId in Tenant plane.");
                }

                return new MultiPlaneRlsWireContext(
                    Plane: "TENANT",
                    TenantId: resolvedTenantGuid?.ToString("D") ?? string.Empty,
                    CompanyId: resolvedCompanyGuid?.ToString("D") ?? string.Empty,
                    UserId: resolvedUserGuid?.ToString("D") ?? string.Empty,
                    ServicePrincipalId: string.Empty);

            case ExecutionPlane.Unspecified:
                return new MultiPlaneRlsWireContext(
                    Plane: string.Empty,
                    TenantId: string.Empty,
                    CompanyId: string.Empty,
                    UserId: resolvedUserGuid?.ToString("D") ?? string.Empty,
                    ServicePrincipalId: string.Empty);

            default:
                throw new ArgumentOutOfRangeException(nameof(context), plane, "Unsupported execution plane value.");
        }
    }

    internal static void ValidateIdentifier(string name, string paramName)
    {
        if (string.IsNullOrWhiteSpace(name) || !SafeIdentifierRegex().IsMatch(name))
        {
            throw new ArgumentException(
                $"Invalid PostgreSQL session variable name: '{name}'. Must be a namespace-qualified PostgreSQL GUC identifier (prefix.name).",
                paramName);
        }
    }
}
