// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System.Collections.Generic;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Configures fail-closed least-privilege verification rules (<c>NOSUPERUSER</c>, <c>NOBYPASSRLS</c>)
/// for runtime PostgreSQL application and bootstrap connections.
/// </summary>
public sealed class PostgreSqlRolePrivilegeOptions
{
    /// <summary>
    /// Gets or sets the list of database role names strictly prohibited for runtime connections
    /// (matched case-insensitively during both offline connection-string parsing and live <c>pg_roles</c> inspection).
    /// </summary>
    /// <value>
    /// A read-only list of prohibited role names. The default value contains
    /// <c>postgres</c>, <c>root</c>, <c>sa</c>, <c>rds_superuser</c>, <c>cloudsqlsuperuser</c>, and <c>azure_pg_admin</c>.
    /// </value>
    public IReadOnlyList<string> ProhibitedUsernames { get; set; } =
    [
        "postgres",
        "root",
        "sa",
        "rds_superuser",
        "cloudsqlsuperuser",
        "azure_pg_admin"
    ];

    /// <summary>
    /// Gets or sets an optional PostgreSQL role name that <c>current_user</c> must be a member of
    /// (verified via <c>pg_has_role(current_user, @RequiredRole, 'MEMBER')</c>), such as <c>app_user</c> or <c>bootstrap_migrator</c>.
    /// </summary>
    /// <value>The required PostgreSQL role name, or <see langword="null"/> to skip role-membership enforcement. The default value is <see langword="null"/>.</value>
    public string? RequiredRoleMembership { get; set; }

    /// <summary>
    /// Gets or sets the command timeout in seconds for the <c>pg_catalog.pg_roles</c> inspection query.
    /// </summary>
    /// <value>A positive command timeout in seconds; non-positive values fall back to <c>10</c> seconds. The default value is <c>10</c> seconds.</value>
    public int CommandTimeoutSeconds { get; set; } = 10;
}
