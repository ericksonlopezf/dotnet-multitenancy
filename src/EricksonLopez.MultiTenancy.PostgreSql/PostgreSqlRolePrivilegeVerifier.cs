// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using Npgsql;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Enforces runtime PostgreSQL least-privilege connection invariants (<c>NOSUPERUSER</c> and <c>NOBYPASSRLS</c>)
/// through both offline connection-string validation and live <c>pg_catalog.pg_roles</c> inspection.
/// </summary>
public static class PostgreSqlRolePrivilegeVerifier
{
    private const string _inspectRoleSql = """
        SELECT
            (r.rolsuper OR sr.rolsuper OR EXISTS (
                SELECT 1 FROM pg_catalog.pg_roles pr
                WHERE pr.rolsuper = true
                  AND (pg_has_role(current_user, pr.oid, 'MEMBER') OR pg_has_role(session_user, pr.oid, 'MEMBER'))
            )) AS rolsuper,
            (r.rolbypassrls OR sr.rolbypassrls OR EXISTS (
                SELECT 1 FROM pg_catalog.pg_roles pr
                WHERE pr.rolbypassrls = true
                  AND (pg_has_role(current_user, pr.oid, 'MEMBER') OR pg_has_role(session_user, pr.oid, 'MEMBER'))
            )) AS rolbypassrls,
            current_user,
            TRUE AS is_member,
            session_user,
            EXISTS (
                SELECT 1
                FROM pg_catalog.pg_class c
                JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r', 'p')
                  AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast', 'migration')
                  AND n.nspname NOT LIKE 'pg_temp%'
                  AND n.nspname NOT LIKE 'pg_toast_temp%'
                  AND (pg_has_role(current_user, c.relowner, 'USAGE') OR pg_has_role(session_user, c.relowner, 'USAGE'))
                  AND c.relforcerowsecurity = false
            ) AS owns_unforced_tables
        FROM pg_catalog.pg_roles r
        JOIN pg_catalog.pg_roles sr ON sr.rolname = session_user
        WHERE r.rolname = current_user;
        """;

    private const string _inspectRoleWithMembershipSql = """
        SELECT
            (r.rolsuper OR sr.rolsuper OR EXISTS (
                SELECT 1 FROM pg_catalog.pg_roles pr
                WHERE pr.rolsuper = true
                  AND (pg_has_role(current_user, pr.oid, 'MEMBER') OR pg_has_role(session_user, pr.oid, 'MEMBER'))
            )) AS rolsuper,
            (r.rolbypassrls OR sr.rolbypassrls OR EXISTS (
                SELECT 1 FROM pg_catalog.pg_roles pr
                WHERE pr.rolbypassrls = true
                  AND (pg_has_role(current_user, pr.oid, 'MEMBER') OR pg_has_role(session_user, pr.oid, 'MEMBER'))
            )) AS rolbypassrls,
            current_user,
            pg_has_role(current_user, @RequiredRole, 'MEMBER') AS is_member,
            session_user,
            EXISTS (
                SELECT 1
                FROM pg_catalog.pg_class c
                JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r', 'p')
                  AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast', 'migration')
                  AND n.nspname NOT LIKE 'pg_temp%'
                  AND n.nspname NOT LIKE 'pg_toast_temp%'
                  AND (pg_has_role(current_user, c.relowner, 'USAGE') OR pg_has_role(session_user, c.relowner, 'USAGE'))
                  AND c.relforcerowsecurity = false
            ) AS owns_unforced_tables
        FROM pg_catalog.pg_roles r
        JOIN pg_catalog.pg_roles sr ON sr.rolname = session_user
        WHERE r.rolname = current_user;
        """;

    private static readonly PostgreSqlRolePrivilegeOptions _defaultOptions = new();

    /// <summary>
    /// Validates a PostgreSQL connection string offline prior to opening any network socket, rejecting missing or prohibited superuser accounts.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string to inspect.</param>
    /// <param name="options">Optional role privilege verification options.</param>
    /// <returns>A successful <see cref="Result{T}"/> containing the configured username when compliant; otherwise, a failure error.</returns>
    public static Result<string> VerifyConnectionString(
        string? connectionString,
        PostgreSqlRolePrivilegeOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return Error.Validation(
                "PostgreSqlRole.EmptyConnectionString",
                "PostgreSQL connection string must not be null or whitespace.");
        }

        var opts = options ?? _defaultOptions;
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or FormatException)
        {
            return Error.Validation(
                "PostgreSqlRole.MalformedConnectionString",
                $"Invalid PostgreSQL connection string format: {ex.Message}");
        }

        var username = builder.Username;
        if (string.IsNullOrWhiteSpace(username))
        {
            return Error.Validation(
                "PostgreSqlRole.MissingUsername",
                "PostgreSQL connection string must explicitly specify a least-privilege Username.");
        }

        if (IsProhibitedRole(username, opts))
        {
            return Error.Forbidden(
                "PostgreSqlRole.ProhibitedUsername",
                $"Runtime database user '{username}' is prohibited. Configure a dedicated least-privilege role (NOSUPERUSER NOBYPASSRLS).");
        }

        return username;
    }

    /// <summary>
    /// Inspects <c>pg_catalog.pg_roles</c> on the active connection and verifies <c>NOSUPERUSER</c>, <c>NOBYPASSRLS</c>,
    /// prohibited role names, and optional role membership.
    /// </summary>
    /// <param name="connection">The database connection to inspect (opened automatically if closed).</param>
    /// <param name="options">Optional role privilege verification options.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Result{T}"/> containing the <see cref="PostgreSqlRolePrivilegeReport"/> if compliant, or a forbidden/failure error.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    public static async Task<Result<PostgreSqlRolePrivilegeReport>> VerifyRuntimeRoleAsync(
        DbConnection connection,
        PostgreSqlRolePrivilegeOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var opts = options ?? _defaultOptions;

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        var hasRequiredMembership = !string.IsNullOrWhiteSpace(opts.RequiredRoleMembership);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = hasRequiredMembership ? _inspectRoleWithMembershipSql : _inspectRoleSql;
        cmd.CommandTimeout = opts.CommandTimeoutSeconds > 0 ? opts.CommandTimeoutSeconds : 10;

        if (hasRequiredMembership)
        {
            var param = cmd.CreateParameter();
            param.ParameterName = "RequiredRole";
            param.DbType = DbType.String;
            param.Value = opts.RequiredRoleMembership!;
            cmd.Parameters.Add(param);
        }

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return Error.Failure(
                "PostgreSqlRole.InspectionFailed",
                "Unable to inspect active PostgreSQL role attributes from pg_catalog.pg_roles.");
        }

        var isSuperuser = reader.GetBoolean(0);
        var canBypassRls = reader.GetBoolean(1);
        var currentRole = reader.GetString(2);
        var isMember = reader.GetBoolean(3);
        var sessionRole = reader.FieldCount >= 5 && !reader.IsDBNull(4) ? reader.GetString(4) : null;
        var ownsUnforcedTables = reader.FieldCount >= 6 && !reader.IsDBNull(5) && reader.GetBoolean(5);

        if (IsProhibitedRole(currentRole, opts))
        {
            var reason = $"Connected PostgreSQL role '{currentRole}' is explicitly prohibited for runtime execution.";
            return Error.Forbidden("PostgreSqlRole.ProhibitedUsername", reason);
        }

        if (!string.IsNullOrWhiteSpace(sessionRole) && IsProhibitedRole(sessionRole, opts))
        {
            var reason = $"Session PostgreSQL role '{sessionRole}' is explicitly prohibited for runtime execution.";
            return Error.Forbidden("PostgreSqlRole.ProhibitedUsername", reason);
        }

        if (isSuperuser)
        {
            var reason = $"Connected PostgreSQL role '{currentRole}' has rolsuper=true (directly, via session_user, or via inherited role membership). Runtime execution strictly requires NOSUPERUSER.";
            return Error.Forbidden("PostgreSqlRole.SuperuserProhibited", reason);
        }

        if (canBypassRls)
        {
            var reason = $"Connected PostgreSQL role '{currentRole}' has rolbypassrls=true (directly, via session_user, or via inherited role membership). Runtime execution strictly requires NOBYPASSRLS.";
            return Error.Forbidden("PostgreSqlRole.BypassRlsProhibited", reason);
        }

        if (ownsUnforcedTables)
        {
            var reason = $"Connected PostgreSQL role '{currentRole}' owns domain tables without FORCE ROW LEVEL SECURITY, permitting RLS owner bypass.";
            return Error.Forbidden("PostgreSqlRole.TableOwnerBypassProhibited", reason);
        }

        if (hasRequiredMembership && !isMember)
        {
            var reason = $"Connected PostgreSQL role '{currentRole}' is not a member of required role '{opts.RequiredRoleMembership}'.";
            return Error.Forbidden("PostgreSqlRole.MissingRequiredRoleMembership", reason);
        }

        return new PostgreSqlRolePrivilegeReport(
            CurrentRole: currentRole,
            IsSuperuser: false,
            CanBypassRls: false,
            IsMemberOfRequiredRole: isMember,
            IsCompliant: true,
            ViolationReason: null);
    }

    /// <summary>
    /// Enforces runtime PostgreSQL least-privilege invariants fail-closed, throwing <see cref="InvalidOperationException"/>
    /// if the connected role is a superuser, has <c>BYPASSRLS</c>, matches a prohibited username, or lacks required role membership.
    /// </summary>
    /// <param name="connection">The database connection to inspect.</param>
    /// <param name="options">Optional role privilege verification options.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the verified compliant <see cref="PostgreSqlRolePrivilegeReport"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Role privilege verification failed.</exception>
    public static async Task<PostgreSqlRolePrivilegeReport> EnsureLeastPrivilegeRoleAsync(
        DbConnection connection,
        PostgreSqlRolePrivilegeOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var result = await VerifyRuntimeRoleAsync(connection, options, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"PostgreSQL least-privilege security gate failed ({result.Error.Code}): {result.Error.Description}");
        }

        return result.Value;
    }

    private static bool IsProhibitedRole(string roleName, PostgreSqlRolePrivilegeOptions options)
    {
        if (options.ProhibitedUsernames is null)
        {
            return false;
        }

        for (var i = 0; i < options.ProhibitedUsernames.Count; i++)
        {
            if (string.Equals(roleName, options.ProhibitedUsernames[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
