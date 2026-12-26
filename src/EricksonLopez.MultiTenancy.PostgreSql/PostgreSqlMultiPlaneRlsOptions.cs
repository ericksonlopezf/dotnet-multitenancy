// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Configures PostgreSQL 16+ transaction-local (<c>set_config(..., true)</c>) multi-plane Row Level Security (RLS)
/// session variables, holding isolation gates, and transaction execution timeouts.
/// </summary>
public sealed class PostgreSqlMultiPlaneRlsOptions
{
    /// <summary>
    /// Gets or sets the PostgreSQL GUC variable name storing the active execution plane wire code (<c>CONTROL</c>, <c>TENANT</c>, <c>M2M</c>, <c>BOOTSTRAP</c>).
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.current_plane"</c>.</value>
    public string PlaneSessionVariable { get; set; } = "app.current_plane";

    /// <summary>
    /// Gets or sets the PostgreSQL GUC variable name storing the active tenant UUID.
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.current_tenant_id"</c>.</value>
    public string TenantSessionVariable { get; set; } = PostgreSqlRlsExtensions.DefaultTenantSessionVariable;

    /// <summary>
    /// Gets or sets the PostgreSQL GUC variable name storing the active holding company or organization unit UUID.
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.current_company_id"</c>.</value>
    public string CompanySessionVariable { get; set; } = PostgreSqlRlsExtensions.DefaultCompanySessionVariable;

    /// <summary>
    /// Gets or sets the PostgreSQL GUC variable name storing the active human user UUID.
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.current_user_id"</c>.</value>
    public string UserSessionVariable { get; set; } = PostgreSqlRlsExtensions.DefaultUserSessionVariable;

    /// <summary>
    /// Gets or sets the PostgreSQL GUC variable name storing the active M2M service principal UUID.
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.current_service_principal_id"</c>.</value>
    public string ServicePrincipalSessionVariable { get; set; } = "app.current_service_principal_id";

    /// <summary>
    /// Gets or sets the transaction-local statement timeout (<c>SET LOCAL statement_timeout</c>).
    /// </summary>
    /// <value>A <see cref="TimeSpan"/> bounding statement execution; <see cref="TimeSpan.Zero"/> or negative omits <c>statement_timeout</c>. The default value is <c>30 seconds</c>.</value>
    public TimeSpan StatementTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets the transaction-local lock acquisition timeout (<c>SET LOCAL lock_timeout</c>).
    /// </summary>
    /// <value>A <see cref="TimeSpan"/> bounding lock waits; <see cref="TimeSpan.Zero"/> or negative omits <c>lock_timeout</c>. The default value is <c>10 seconds</c>.</value>
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="ExecutionPlane.Tenant"/> transactions fail closed
    /// when <c>TenantId</c> is empty.
    /// </summary>
    /// <value>
    /// <see langword="true"/> to require a non-empty tenant identifier; <see langword="false"/> to allow pre-tenant
    /// onboarding or selection transactions relying on empty GUC fail-closed RLS. The default value is <c>false</c>.
    /// </value>
    public bool RequireTenantInTenantPlane { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="ExecutionPlane.Tenant"/> transactions fail closed
    /// when <c>CompanyId</c> is empty (1:N Holding mode).
    /// </summary>
    /// <value><see langword="true"/> to require a company identifier in the tenant plane; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool RequireCompanyInTenantPlane { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="ExecutionPlane.M2M"/> transactions fail closed
    /// when <c>CompanyId</c> is empty (1:N Holding mode).
    /// </summary>
    /// <value><see langword="true"/> to require a company identifier in the M2M plane; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool RequireCompanyInM2MPlane { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="ExecutionPlane.Control"/> transactions fail closed
    /// when contaminated with non-empty tenant, company, or service principal identifiers.
    /// </summary>
    /// <value><see langword="true"/> to reject contaminated control-plane contexts; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool RejectContaminatedControlPlane { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether transactions with <see cref="ExecutionPlane.Unspecified"/> fail closed
    /// instead of initializing empty GUC values.
    /// </summary>
    /// <value><see langword="true"/> to throw when the plane is unspecified; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool FailClosedOnUnspecifiedPlane { get; set; }
}
