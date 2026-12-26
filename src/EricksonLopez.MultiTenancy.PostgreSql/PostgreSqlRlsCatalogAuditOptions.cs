// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System.Collections.Generic;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Configures comprehensive PostgreSQL catalog Row Level Security (RLS) structural verification across domain schemas.
/// </summary>
public sealed class PostgreSqlRlsCatalogAuditOptions
{
    /// <summary>
    /// Gets or sets the database schemas excluded from mandatory RLS enforcement checks
    /// (temporary schemas prefixed with <c>pg_temp</c> or <c>pg_toast_temp</c> are also excluded automatically).
    /// </summary>
    /// <value>
    /// A read-only list of schema names excluded from verification.
    /// The default value contains <c>"pg_catalog"</c>, <c>"information_schema"</c>, <c>"pg_toast"</c>, and <c>"migration"</c>.
    /// </value>
    public IReadOnlyList<string> ExcludedSchemas { get; set; } =
    [
        "pg_catalog",
        "information_schema",
        "pg_toast",
        "migration"
    ];

    /// <summary>
    /// Gets or sets a value indicating whether every audited base and partitioned parent table must have <c>FORCE ROW LEVEL SECURITY</c> enabled.
    /// </summary>
    /// <value><see langword="true"/> to require <c>FORCE ROW LEVEL SECURITY</c>; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool RequireForceRls { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether every audited base and partitioned parent table must define at least one <c>RESTRICTIVE</c> policy (<c>polpermissive = false</c>).
    /// </summary>
    /// <value><see langword="true"/> to require at least one <c>RESTRICTIVE</c> policy; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool RequireRestrictivePolicy { get; set; } = true;
}
