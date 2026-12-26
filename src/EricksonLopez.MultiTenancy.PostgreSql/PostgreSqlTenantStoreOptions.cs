// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Provides configuration options for <see cref="PostgreSqlTenantStore{TTenant}"/>.
/// </summary>
public sealed class PostgreSqlTenantStoreOptions
{
    /// <summary>
    /// Gets or sets the PostgreSQL database connection string used to connect to the tenant store database.
    /// </summary>
    /// <value>The PostgreSQL connection string, or <see langword="null"/> when using an injected <c>NpgsqlDataSource</c> or connection factory. The default value is <see langword="null"/>.</value>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// Gets or sets the database schema name containing the tenants table.
    /// </summary>
    /// <value>The PostgreSQL schema name. The default value is <c>"public"</c>.</value>
    public string Schema { get; set; } = "public";

    /// <summary>
    /// Gets or sets the database table name storing tenant records.
    /// </summary>
    /// <value>The PostgreSQL table name. The default value is <c>"tenants"</c>.</value>
    public string TableName { get; set; } = "tenants";

    /// <summary>
    /// Gets or sets the column name for the primary tenant identifier (<c>UUID</c>/<c>Guid</c>).
    /// </summary>
    /// <value>The primary identifier column name. The default value is <c>"id"</c>.</value>
    public string IdColumn { get; set; } = "id";

    /// <summary>
    /// Gets or sets the column name for the tenant human-readable name or lookup identifier.
    /// </summary>
    /// <value>The tenant name column name. The default value is <c>"name"</c>.</value>
    public string NameColumn { get; set; } = "name";

    /// <summary>
    /// Gets or sets the column name for the tenant-specific connection string.
    /// </summary>
    /// <value>The connection string column name. The default value is <c>"connection_string"</c>.</value>
    public string ConnectionStringColumn { get; set; } = "connection_string";

    /// <summary>
    /// Gets or sets the column name indicating whether the tenant is active.
    /// </summary>
    /// <value>The active flag column name. The default value is <c>"is_active"</c>.</value>
    public string IsActiveColumn { get; set; } = "is_active";

    /// <summary>
    /// Gets or sets the column name storing additional properties (JSON/JSONB or key-value dictionary).
    /// </summary>
    /// <value>The properties column name. The default value is <c>"properties"</c>.</value>
    public string PropertiesColumn { get; set; } = "properties";

    /// <summary>
    /// Gets or sets an optional custom SQL query for retrieving a tenant by ID.
    /// Must accept an <c>@Id</c> parameter.
    /// </summary>
    /// <value>A custom SQL statement, or <see langword="null"/> to generate SQL from configured schema, table, and column names. The default value is <see langword="null"/>.</value>
    public string? CustomSelectByIdQuery { get; set; }

    /// <summary>
    /// Gets or sets an optional custom SQL query for retrieving a tenant by string identifier or name.
    /// Must accept an <c>@Identifier</c> parameter and optional <c>@ParsedId</c> parameter.
    /// </summary>
    /// <value>A custom SQL statement, or <see langword="null"/> to generate SQL from configured schema, table, and column names. The default value is <see langword="null"/>.</value>
    public string? CustomSelectByIdentifierQuery { get; set; }

    /// <summary>
    /// Gets or sets an optional custom SQL query for streaming all tenants via <see cref="PostgreSqlTenantStore{TTenant}.GetAllStreamAsync"/>.
    /// </summary>
    /// <value>A custom SQL statement, or <see langword="null"/> to generate SQL from configured schema, table, and column names. The default value is <see langword="null"/>.</value>
    public string? CustomSelectAllQuery { get; set; }
}
