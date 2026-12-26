// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Provides diagnostic and validation utilities for PostgreSQL Row Level Security (RLS) policies.
/// </summary>
public static class PostgreSqlRlsDiagnostics
{
    private const string _rlsVerificationSql = """
        SELECT 
            c.relname AS TableName,
            c.relrowsecurity AS HasRlsEnabled,
            c.relforcerowsecurity AS HasForceRlsEnabled
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = @SchemaParam AND c.relkind IN ('r', 'p');
        """;

    private const string _strictCatalogAuditSql = """
        SELECT
            n.nspname AS SchemaName,
            c.relname AS TableName,
            c.relrowsecurity AS HasRlsEnabled,
            c.relforcerowsecurity AS HasForceRlsEnabled,
            (
                EXISTS (
                    SELECT 1
                    FROM pg_catalog.pg_policy pp
                    WHERE pp.polrelid = c.oid
                      AND pp.polpermissive = true
                )
                AND (
                    EXISTS (
                        SELECT 1
                        FROM pg_catalog.pg_policy pr_all
                        WHERE pr_all.polrelid = c.oid
                          AND pr_all.polpermissive = false
                          AND pr_all.polcmd = '*'
                          AND pr_all.polwithcheck IS NOT NULL
                    )
                    OR (
                        EXISTS (SELECT 1 FROM pg_catalog.pg_policy pr_r WHERE pr_r.polrelid = c.oid AND pr_r.polpermissive = false AND pr_r.polcmd = 'r')
                        AND EXISTS (SELECT 1 FROM pg_catalog.pg_policy pr_a WHERE pr_a.polrelid = c.oid AND pr_a.polpermissive = false AND pr_a.polcmd = 'a' AND pr_a.polwithcheck IS NOT NULL)
                        AND EXISTS (SELECT 1 FROM pg_catalog.pg_policy pr_w WHERE pr_w.polrelid = c.oid AND pr_w.polpermissive = false AND pr_w.polcmd = 'w' AND pr_w.polwithcheck IS NOT NULL)
                        AND EXISTS (SELECT 1 FROM pg_catalog.pg_policy pr_d WHERE pr_d.polrelid = c.oid AND pr_d.polpermissive = false AND pr_d.polcmd = 'd')
                    )
                )
                AND NOT EXISTS (
                    SELECT 1
                    FROM pg_catalog.pg_policy pw
                    WHERE pw.polrelid = c.oid
                      AND pw.polcmd IN ('*', 'a', 'w')
                      AND pw.polwithcheck IS NULL
                )
            ) AS HasRestrictivePolicy
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p')
          AND n.nspname NOT LIKE 'pg_temp%'
          AND n.nspname NOT LIKE 'pg_toast_temp%'
        ORDER BY n.nspname, c.relname;
        """;

    private static readonly PostgreSqlRlsCatalogAuditOptions _defaultCatalogAuditOptions = new();

    /// <summary>
    /// Validates that all tables with Row Level Security enabled in the specified schema also have
    /// <c>FORCE ROW LEVEL SECURITY</c> enabled, preventing table owners and privileged roles from
    /// accidentally bypassing tenant isolation policies.
    /// </summary>
    /// <param name="connection">The database connection to inspect.</param>
    /// <param name="schemaName">The database schema to inspect (default is <c>"public"</c>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous validation operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="schemaName"/> is <see langword="null"/>, empty, or consists only of white-space characters.</exception>
    /// <exception cref="InvalidOperationException">One or more tables have RLS enabled without <c>FORCE ROW LEVEL SECURITY</c>.</exception>
    public static async Task ValidateRlsPoliciesAsync(
        DbConnection connection,
        string schemaName = "public",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (string.IsNullOrWhiteSpace(schemaName))
        {
            throw new ArgumentException("Schema name must not be null or whitespace.", nameof(schemaName));
        }

        if (connection.State != ConnectionState.Open)
        {
            // Stryker disable once boolean : ConfigureAwait optimization
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = _rlsVerificationSql;

        var param = cmd.CreateParameter();
        // Stryker disable once equality : Null parameter check
        if (param is not null)
        {
            param.ParameterName = "@SchemaParam";
            param.Value = schemaName;
            cmd.Parameters.Add(param);
        }

        // Stryker disable once boolean : ConfigureAwait optimization
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        // Stryker disable once boolean : ConfigureAwait optimization
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var tableName = reader.GetString(0);
            var hasRls = reader.GetBoolean(1);
            var hasForceRls = reader.GetBoolean(2);

            if (!hasRls)
            {
                throw new InvalidOperationException(
                    $"Table '{tableName}' does not have Row Level Security enabled. " +
                    $"Execute 'ALTER TABLE {tableName} ENABLE ROW LEVEL SECURITY; ALTER TABLE {tableName} FORCE ROW LEVEL SECURITY;' to enforce tenant isolation.");
            }

            if (!hasForceRls)
            {
                throw new InvalidOperationException(
                    $"Table '{tableName}' has Row Level Security enabled but lacks FORCE ROW LEVEL SECURITY. " +
                    $"Execute 'ALTER TABLE {tableName} FORCE ROW LEVEL SECURITY;' to prevent owner bypass.");
            }
        }
    }

    /// <summary>
    /// Audits all non-excluded base and partitioned parent tables (<c>relkind IN ('r', 'p')</c>) in <c>pg_catalog</c>
    /// to verify <c>ENABLE ROW LEVEL SECURITY</c>, <c>FORCE ROW LEVEL SECURITY</c>, and <c>RESTRICTIVE</c> policy presence.
    /// </summary>
    /// <param name="connection">The database connection to inspect.</param>
    /// <param name="options">Optional excluded schemas and policy enforcement requirements.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A successful <see cref="EricksonLopez.Result.Result"/> when 100% of audited tables comply; otherwise, a failure error listing offending tables.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    public static async Task<EricksonLopez.Result.Result> VerifyStrictRlsCatalogAsync(
        DbConnection connection,
        PostgreSqlRlsCatalogAuditOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var opts = options ?? _defaultCatalogAuditOptions;

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        var excluded = new HashSet<string>(opts.ExcludedSchemas ?? [], StringComparer.OrdinalIgnoreCase);
        var violations = new List<string>();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = _strictCatalogAuditSql;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var schemaName = reader.GetString(0);
            if (excluded.Contains(schemaName)
                || schemaName.StartsWith("pg_temp", StringComparison.OrdinalIgnoreCase)
                || schemaName.StartsWith("pg_toast_temp", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var tableName = reader.GetString(1);
            var hasRls = reader.GetBoolean(2);
            var hasForceRls = reader.GetBoolean(3);
            var hasRestrictive = reader.GetBoolean(4);

            if (!hasRls)
            {
                violations.Add($"{schemaName}.{tableName} (RLS disabled)");
                continue;
            }

            if (opts.RequireForceRls && !hasForceRls)
            {
                violations.Add($"{schemaName}.{tableName} (missing FORCE ROW LEVEL SECURITY)");
            }

            if (opts.RequireRestrictivePolicy && !hasRestrictive)
            {
                violations.Add($"{schemaName}.{tableName} (missing RESTRICTIVE policy)");
            }
        }

        if (violations.Count > 0)
        {
            return Error.Failure(
                "PostgreSqlRls.CatalogAuditFailed",
                $"RLS catalog verification failed on {violations.Count} table violation(s): {string.Join(", ", violations)}.");
        }

        return EricksonLopez.Result.Result.Success();
    }

    /// <summary>
    /// Enforces <see cref="VerifyStrictRlsCatalogAsync"/> fail-closed, throwing <see cref="InvalidOperationException"/>
    /// if any non-excluded base or partitioned table violates RLS, <c>FORCE RLS</c>, or <c>RESTRICTIVE</c> policy invariants.
    /// </summary>
    /// <param name="connection">The database connection to inspect.</param>
    /// <param name="options">Optional excluded schemas and policy enforcement requirements.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous validation gate.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">One or more tables violated RLS catalog invariants.</exception>
    public static async Task EnsureStrictRlsCatalogAsync(
        DbConnection connection,
        PostgreSqlRlsCatalogAuditOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var result = await VerifyStrictRlsCatalogAsync(connection, options, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error.Description);
        }
    }
}
