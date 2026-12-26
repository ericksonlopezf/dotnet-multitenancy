// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Provides unified single-roundtrip (1-RTT) PostgreSQL 16+ transaction-local (<c>set_config(..., true)</c>) initialization
/// combining multi-plane GUCs (<c>plane</c>, <c>tenant_id</c>, <c>company_id</c>, <c>user_id</c>, <c>service_principal_id</c>)
/// with organization branch hierarchy GUCs (<c>branch_id</c>, <c>all_branches_allowed</c>, <c>current_branch_ids</c>)
/// and runtime least-privilege / <c>FORCE ROW LEVEL SECURITY</c> verification.
/// </summary>
public static class UnifiedMultiPlaneRlsExtensions
{
    private const string _defaultBranchSessionVariable = "app.current_branch_id";
    private const string _defaultAllBranchesSessionVariable = "app.all_branches_allowed";
    private const string _defaultBranchIdsSessionVariable = "app.current_branch_ids";

    /// <summary>
    /// Initializes all multi-plane and organization/branch RLS session variables in a SINGLE SQL roundtrip
    /// strictly bound to <paramref name="transaction"/> via <c>set_config(..., true)</c> (<c>is_local = true</c>).
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The mandatory active database transaction.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="branchContext">Optional compound branch context providing <see cref="IBranchContext.AllBranchesAllowed"/> and <see cref="IBranchContext.AllowedBranchIds"/>.</param>
    /// <param name="explicitTenantId">Optional explicit tenant UUID override.</param>
    /// <param name="explicitCompanyId">Optional explicit company UUID override.</param>
    /// <param name="explicitBranchId">Optional explicit active branch UUID override.</param>
    /// <param name="options">Optional multi-plane RLS GUC options.</param>
    /// <param name="branchSessionVariable">Session variable name for active branch UUID (default: <c>app.current_branch_id</c>).</param>
    /// <param name="allBranchesSessionVariable">Session variable name for unrestricted branch access flag (default: <c>app.all_branches_allowed</c>).</param>
    /// <param name="branchIdsSessionVariable">Session variable name for comma-delimited branch UUID allowlist (default: <c>app.current_branch_ids</c>).</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more GUC session variable names are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>, or multi-plane or branch authorization invariants failed.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern", Justification = "All GUC variable names are validated by SafeIdentifierRegex and timeout values are formatted as InvariantCulture integers; runtime context values are parameterized.")]
    public static async Task ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(
        this DbConnection connection,
        DbTransaction transaction,
        IMultiPlaneContext? context,
        IBranchContext? branchContext = null,
        Guid? explicitTenantId = null,
        Guid? explicitCompanyId = null,
        Guid? explicitBranchId = null,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        string branchSessionVariable = _defaultBranchSessionVariable,
        string allBranchesSessionVariable = _defaultAllBranchesSessionVariable,
        string branchIdsSessionVariable = _defaultBranchIdsSessionVariable,
        CancellationToken cancellationToken = default) =>
        await ApplyUnifiedCoreAsync(
            connection,
            transaction,
            context,
            branchContext,
            explicitTenantId,
            explicitCompanyId,
            explicitBranchId,
            readOnly: false,
            options,
            branchSessionVariable,
            allBranchesSessionVariable,
            branchIdsSessionVariable,
            cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Initializes <c>SET TRANSACTION READ ONLY;</c> together with all multi-plane and organization/branch RLS GUC variables
    /// in a SINGLE SQL roundtrip strictly using <c>set_config(..., true)</c>.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The mandatory active database transaction.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="branchContext">Optional compound branch context providing <see cref="IBranchContext.AllBranchesAllowed"/> and <see cref="IBranchContext.AllowedBranchIds"/>.</param>
    /// <param name="options">Optional multi-plane RLS GUC options.</param>
    /// <param name="branchSessionVariable">Session variable name for active branch UUID (default: <c>app.current_branch_id</c>).</param>
    /// <param name="allBranchesSessionVariable">Session variable name for unrestricted branch access flag (default: <c>app.all_branches_allowed</c>).</param>
    /// <param name="branchIdsSessionVariable">Session variable name for comma-delimited branch UUID allowlist (default: <c>app.current_branch_ids</c>).</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more GUC session variable names are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>, or multi-plane or branch authorization invariants failed.</exception>
    public static async Task ApplyUnifiedMultiPlaneAndOrgReadOnlyRlsAsync(
        this DbConnection connection,
        DbTransaction transaction,
        IMultiPlaneContext? context,
        IBranchContext? branchContext = null,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        string branchSessionVariable = _defaultBranchSessionVariable,
        string allBranchesSessionVariable = _defaultAllBranchesSessionVariable,
        string branchIdsSessionVariable = _defaultBranchIdsSessionVariable,
        CancellationToken cancellationToken = default) =>
        await ApplyUnifiedCoreAsync(
            connection,
            transaction,
            context,
            branchContext,
            explicitTenantId: null,
            explicitCompanyId: null,
            explicitBranchId: null,
            readOnly: true,
            options,
            branchSessionVariable,
            allBranchesSessionVariable,
            branchIdsSessionVariable,
            cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Strongly-typed <see cref="NpgsqlConnection"/> overload for <see cref="ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(DbConnection, DbTransaction, IMultiPlaneContext?, IBranchContext?, Guid?, Guid?, Guid?, PostgreSqlMultiPlaneRlsOptions?, string, string, string, CancellationToken)"/>.
    /// </summary>
    /// <param name="connection">The open Npgsql database connection.</param>
    /// <param name="transaction">The mandatory active Npgsql transaction.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="branchContext">Optional compound branch context.</param>
    /// <param name="explicitTenantId">Optional explicit tenant UUID override.</param>
    /// <param name="explicitCompanyId">Optional explicit company UUID override.</param>
    /// <param name="explicitBranchId">Optional explicit active branch UUID override.</param>
    /// <param name="options">Optional multi-plane RLS GUC options.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more GUC session variable names are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>, or multi-plane or branch authorization invariants failed.</exception>
    [ExcludeFromCodeCoverage(Justification = "Strongly-typed Npgsql forwarding wrapper.")]
    public static Task ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(
        this NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IMultiPlaneContext? context,
        IBranchContext? branchContext = null,
        Guid? explicitTenantId = null,
        Guid? explicitCompanyId = null,
        Guid? explicitBranchId = null,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ((DbConnection)connection).ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(
            transaction,
            context,
            branchContext,
            explicitTenantId,
            explicitCompanyId,
            explicitBranchId,
            options,
            cancellationToken: cancellationToken);

    /// <summary>
    /// Verifies at startup or health-check time that the active and session PostgreSQL database roles are least-privilege
    /// (<c>rolsuper = false</c>, <c>rolbypassrls = false</c>, and not a member of any superuser/bypassrls role),
    /// throwing <see cref="InvalidOperationException"/> if violated.
    /// </summary>
    /// <param name="connection">An open PostgreSQL connection.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> that completes when the runtime role passes least-privilege RLS verification.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The connected role could not be inspected or holds superuser/BYPASSRLS privileges.</exception>
    public static async Task VerifyLeastPrivilegeRuntimeRoleAsync(
        this DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        const string sql = """
            SELECT
                current_user AS RoleName,
                (r.rolsuper
                 OR sr.rolsuper
                 OR EXISTS (
                     SELECT 1 FROM pg_catalog.pg_roles pr
                     WHERE pr.rolsuper
                       AND (pg_has_role(current_user, pr.oid, 'MEMBER') OR pg_has_role(session_user, pr.oid, 'MEMBER'))
                 )) AS IsSuperuser,
                (r.rolbypassrls
                 OR sr.rolbypassrls
                 OR EXISTS (
                     SELECT 1 FROM pg_catalog.pg_roles pr
                     WHERE pr.rolbypassrls
                       AND (pg_has_role(current_user, pr.oid, 'MEMBER') OR pg_has_role(session_user, pr.oid, 'MEMBER'))
                 )) AS HasBypassRls
            FROM pg_catalog.pg_roles r
            JOIN pg_catalog.pg_roles sr ON sr.rolname = session_user
            WHERE r.rolname = current_user;
            """;

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;

        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Unable to inspect runtime PostgreSQL role privileges from pg_catalog.pg_roles.");
        }

        var roleName = reader.GetString(0);
        var isSuperuser = reader.GetBoolean(1);
        var hasBypassRls = reader.GetBoolean(2);

        if (isSuperuser || hasBypassRls)
        {
            throw new InvalidOperationException(
                $"Runtime RLS isolation violation: connected PostgreSQL role '{roleName}' (or its session_user / inherited role memberships) has superuser={isSuperuser} or bypassrls={hasBypassRls}. Runtime connections MUST use a NOSUPERUSER NOBYPASSRLS role.");
        }
    }

    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern", Justification = "Session variable names are strictly validated by MultiPlaneRlsWireContext.ValidateIdentifier; runtime values are parameterized.")]
    private static async Task ApplyUnifiedCoreAsync(
        DbConnection connection,
        DbTransaction transaction,
        IMultiPlaneContext? context,
        IBranchContext? branchContext,
        Guid? explicitTenantId,
        Guid? explicitCompanyId,
        Guid? explicitBranchId,
        bool readOnly,
        PostgreSqlMultiPlaneRlsOptions? options,
        string branchSessionVariable,
        string allBranchesSessionVariable,
        string branchIdsSessionVariable,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (transaction is null)
        {
            throw new InvalidOperationException(
                "Unified PostgreSQL RLS initialization requires an active DbTransaction so set_config(..., true) remains strictly transaction-local.");
        }

        var opts = options ?? MultiPlaneRlsWireContext._defaultOptions;
        MultiPlaneRlsWireContext.ValidateIdentifier(branchSessionVariable, nameof(branchSessionVariable));
        MultiPlaneRlsWireContext.ValidateIdentifier(allBranchesSessionVariable, nameof(allBranchesSessionVariable));
        MultiPlaneRlsWireContext.ValidateIdentifier(branchIdsSessionVariable, nameof(branchIdsSessionVariable));

        var wire = MultiPlaneRlsWireContext.Resolve(context, explicitTenantId, explicitCompanyId, opts);
        var resolvedBranchGuid = explicitBranchId.HasValue && explicitBranchId.Value != Guid.Empty
            ? explicitBranchId
            : (branchContext?.BranchId is { } b1 && b1 != Guid.Empty
                ? b1
                : (context?.BranchId is { } b2 && b2 != Guid.Empty ? b2 : (Guid?)null));

        var isTenantOrM2M = wire.Plane is "TENANT" or "M2M";
        var allBranchesAllowed = isTenantOrM2M && (branchContext?.AllBranchesAllowed ?? false);
        var allBranchesWire = isTenantOrM2M ? (allBranchesAllowed ? "true" : "false") : "false";

        var branchIdsWire = string.Empty;
        if (isTenantOrM2M && !allBranchesAllowed)
        {
            if (branchContext is not null)
            {
                var allowed = branchContext.AllowedBranchIds;
                if (resolvedBranchGuid.HasValue && (allowed is null || !allowed.Contains(resolvedBranchGuid.Value)))
                {
                    throw new InvalidOperationException(
                        $"Fail-closed RLS gate: Branch '{resolvedBranchGuid.Value}' is not authorized in AllowedBranchIds for the current execution context.");
                }

                if (allowed is { Count: > 0 })
                {
                    branchIdsWire = string.Join(",", allowed.Where(static id => id != Guid.Empty).Select(static id => id.ToString("D")));
                }
            }
            else if (resolvedBranchGuid.HasValue)
            {
                branchIdsWire = resolvedBranchGuid.Value.ToString("D");
            }
        }

        var branchIdWire = isTenantOrM2M && resolvedBranchGuid.HasValue ? resolvedBranchGuid.Value.ToString("D") : string.Empty;

        cancellationToken.ThrowIfCancellationRequested();

        var sb = new StringBuilder(480);
        if (readOnly)
        {
            sb.Append("SET TRANSACTION READ ONLY; ");
        }

        sb.Append("SELECT set_config('").Append(opts.PlaneSessionVariable).Append("', @Plane, true), ")
          .Append("set_config('").Append(opts.TenantSessionVariable).Append("', @TenantId, true), ")
          .Append("set_config('").Append(opts.CompanySessionVariable).Append("', @CompanyId, true), ")
          .Append("set_config('").Append(branchSessionVariable).Append("', @BranchId, true), ")
          .Append("set_config('").Append(allBranchesSessionVariable).Append("', @AllBranches, true), ")
          .Append("set_config('").Append(branchIdsSessionVariable).Append("', @BranchIds, true), ")
          .Append("set_config('").Append(opts.UserSessionVariable).Append("', @UserId, true), ")
          .Append("set_config('").Append(opts.ServicePrincipalSessionVariable).Append("', @ServicePrincipalId, true);");

        if (opts.StatementTimeout > TimeSpan.Zero)
        {
            var statementMs = Math.Max(1L, (long)Math.Ceiling(opts.StatementTimeout.TotalMilliseconds));
            sb.Append(" SET LOCAL statement_timeout = '")
              .Append(statementMs.ToString(CultureInfo.InvariantCulture))
              .Append("';");
        }

        if (opts.LockTimeout > TimeSpan.Zero)
        {
            var lockMs = Math.Max(1L, (long)Math.Ceiling(opts.LockTimeout.TotalMilliseconds));
            sb.Append(" SET LOCAL lock_timeout = '")
              .Append(lockMs.ToString(CultureInfo.InvariantCulture))
              .Append("';");
        }

        await using var command = connection.CreateCommand();
        command.CommandText = sb.ToString();
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;

        AddStringParameter(command, "Plane", wire.Plane);
        AddStringParameter(command, "TenantId", wire.TenantId);
        AddStringParameter(command, "CompanyId", wire.CompanyId);
        AddStringParameter(command, "BranchId", branchIdWire);
        AddStringParameter(command, "AllBranches", allBranchesWire);
        AddStringParameter(command, "BranchIds", branchIdsWire);
        AddStringParameter(command, "UserId", wire.UserId);
        AddStringParameter(command, "ServicePrincipalId", wire.ServicePrincipalId);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void AddStringParameter(DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.String;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
