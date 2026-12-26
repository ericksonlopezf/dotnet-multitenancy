// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Specifies configuration options for PostgreSQL Row Level Security session variables and execution limits.
/// </summary>
public sealed class OrganizationRlsOptions
{
    /// <summary>
    /// Specifies the default maximum number of branch identifiers allowed in the GUC session variable before
    /// throwing an <see cref="InvalidOperationException"/> or falling back to a temporary table (<c>200</c>).
    /// </summary>
    public const int DefaultMaxAllowedBranchIds = 200;

    /// <summary>
    /// Gets or sets the maximum allowed number of branch identifiers serialized into the GUC session variable.
    /// </summary>
    /// <value>A positive integer threshold. The default value is <see cref="DefaultMaxAllowedBranchIds"/> (<c>200</c>).</value>
    public int MaxAllowedBranchIds { get; set; } = DefaultMaxAllowedBranchIds;

    /// <summary>
    /// Gets or sets a value indicating whether hierarchies exceeding <see cref="MaxAllowedBranchIds"/> should
    /// automatically fall back to creating and populating a transaction-scoped temporary table instead of throwing an exception.
    /// </summary>
    /// <value><see langword="true"/> to create a transaction-scoped temporary table fallback; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool EnableTemporaryTableFallback { get; set; }

    /// <summary>
    /// Gets or sets the name of the transaction-scoped temporary table created when <see cref="EnableTemporaryTableFallback"/> is enabled.
    /// </summary>
    /// <value>A valid SQL identifier for the temporary table. The default value is <c>"temp_allowed_branches"</c>.</value>
    public string TemporaryBranchTableName { get; set; } = "temp_allowed_branches";

    /// <summary>
    /// Gets or sets the PostgreSQL session configuration variable indicating whether temporary table mode is active.
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.using_branch_temp_table"</c>.</value>
    public string UsingBranchTempTableSessionVariable { get; set; } = "app.using_branch_temp_table";

    /// <summary>
    /// Gets or sets the PostgreSQL session configuration variable for the tenant identifier.
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.current_tenant_id"</c>.</value>
    public string TenantSessionVariable { get; set; } = "app.current_tenant_id";

    /// <summary>
    /// Gets or sets the PostgreSQL session configuration variable for the company identifier.
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.current_company_id"</c>.</value>
    public string CompanySessionVariable { get; set; } = "app.current_company_id";

    /// <summary>
    /// Gets or sets the PostgreSQL session configuration variable for the authorized branch identifiers.
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.current_branch_ids"</c>.</value>
    public string BranchIdsSessionVariable { get; set; } = "app.current_branch_ids";

    /// <summary>
    /// Gets or sets the PostgreSQL session configuration variable indicating if all branches are allowed.
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.all_branches_allowed"</c>.</value>
    public string AllBranchesSessionVariable { get; set; } = "app.all_branches_allowed";

    /// <summary>
    /// Gets or sets the PostgreSQL session configuration variable for RLS bypass.
    /// </summary>
    /// <value>A namespace-qualified PostgreSQL GUC identifier. The default value is <c>"app.bypass_rls"</c>.</value>
    public string BypassRlsSessionVariable { get; set; } = "app.bypass_rls";

    /// <summary>
    /// Gets or sets the statement timeout applied to enterprise transactions.
    /// </summary>
    /// <value>A <see cref="TimeSpan"/> specifying the transaction statement timeout; non-positive values omit setting <c>statement_timeout</c>. The default value is <c>30 seconds</c>.</value>
    public TimeSpan StatementTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
