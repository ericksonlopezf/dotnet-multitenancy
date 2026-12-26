// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Provides advanced PostgreSQL Row Level Security (RLS) integration for compound organization hierarchies (Tenant + Company + Branch).
/// Enforces transaction-local GUC variables (<c>is_local = true</c>) to guarantee total connection pool isolation.
/// </summary>
public static partial class PostgreSqlOrganizationRlsExtensions
{
    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)+$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SafeIdentifierRegex();

    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]{0,62}$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SafeTempTableIdentifierRegex();

    private static readonly OrganizationRlsOptions _defaultOptions = new();

    private static void ValidateIdentifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !SafeIdentifierRegex().IsMatch(name))
        {
            throw new ArgumentException($"Invalid session variable name: '{name}'. Must be a namespace-qualified PostgreSQL GUC identifier (prefix.name).", nameof(name));
        }
    }

    private static void ValidateTempTableIdentifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !SafeTempTableIdentifierRegex().IsMatch(name))
        {
            throw new ArgumentException($"Invalid session variable name or temporary table identifier: '{name}'.", nameof(name));
        }
    }

    /// <summary>
    /// Establishes the full compound organization context (Tenant, Company, Branches) for Row Level Security on an active transaction.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The active transaction within which <c>set_config(..., true)</c> is executed.</param>
    /// <param name="context">The organization context containing hierarchy identifiers.</param>
    /// <param name="options">Optional custom RLS session variable options.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names or temporary table identifiers in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>, or the branch count exceeds <see cref="OrganizationRlsOptions.MaxAllowedBranchIds"/> without temporary table fallback enabled.</exception>
    /// <exception cref="TenantNotFoundException"><paramref name="context"/> is unresolved or has an empty tenant identifier.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern", Justification = "Session variable and temporary table names are strictly validated against compiled regex allowlists; values are parameterized via DbParameter.")]
    public static async Task SetOrganizationRlsContextAsync(
        this DbConnection connection,
        DbTransaction transaction,
        IOrganizationContext context,
        OrganizationRlsOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(context);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "PostgreSQL RLS context must be established inside an active transaction (is_local = true) to prevent connection pool contamination.");
        }

        // Stryker disable once logical : Guard clause for valid resolved tenant context
        if (!context.IsResolved || context.Tenant is null || context.Tenant.Id.Value == Guid.Empty)
        {
            throw new TenantNotFoundException("Cannot establish PostgreSQL Organization RLS context because the tenant context is unresolved or empty.");
        }

        var opts = options ?? _defaultOptions;
        ValidateIdentifier(opts.TenantSessionVariable);
        ValidateIdentifier(opts.CompanySessionVariable);
        ValidateIdentifier(opts.AllBranchesSessionVariable);
        ValidateIdentifier(opts.BranchIdsSessionVariable);
        ValidateIdentifier(opts.UsingBranchTempTableSessionVariable);

        // 1. Tenant Isolation
        await ExecuteNonQueryAsync(
            connection,
            transaction,
            $"SELECT set_config('{opts.TenantSessionVariable}', @TenantId, true)",
            "TenantId",
            context.Tenant.Id.Value.ToString(),
            cancellationToken).ConfigureAwait(false);

        // 2. Company Isolation (explicitly clear to '' when absent to prevent stale secondary GUC carry-over)
        var companyValue = context.HasCompanyContext && context.CompanyId.HasValue && context.CompanyId.Value != Guid.Empty
            ? context.CompanyId.Value.ToString()
            : string.Empty;
        await ExecuteNonQueryAsync(
            connection,
            transaction,
            $"SELECT set_config('{opts.CompanySessionVariable}', @CompanyId, true)",
            "CompanyId",
            companyValue,
            cancellationToken).ConfigureAwait(false);

        // 3. Branch Isolation (1 or N branches)
        var allBranches = context.AllBranchesAllowed;
        await ExecuteNonQueryAsync(
            connection,
            transaction,
            $"SELECT set_config('{opts.AllBranchesSessionVariable}', @AllBranches, true)",
            "AllBranches",
            allBranches ? "true" : "false",
            cancellationToken).ConfigureAwait(false);

        if (!allBranches && context.AllowedBranchIds is not null && context.AllowedBranchIds.Count > 0)
        {
            var branchCount = context.AllowedBranchIds.Count;
            if (branchCount > opts.MaxAllowedBranchIds)
            {
                if (!opts.EnableTemporaryTableFallback)
                {
                    throw new InvalidOperationException(
                        $"The number of authorized branch identifiers ({branchCount}) exceeds the safe PostgreSQL GUC limit of {opts.MaxAllowedBranchIds}. " +
                        "Serialized GUC variables risk byte limit overflow and severe query degradation on large hierarchies. " +
                        "Enable temporary table fallback via OrganizationRlsOptions.EnableTemporaryTableFallback or set AllBranchesAllowed to true.");
                }

                ValidateTempTableIdentifier(opts.TemporaryBranchTableName);

                // Clear serialized branch_ids GUC when switching to temp-table mode
                await ExecuteNonQueryAsync(
                    connection,
                    transaction,
                    $"SELECT set_config('{opts.BranchIdsSessionVariable}', @BranchIds, true)",
                    "BranchIds",
                    string.Empty,
                    cancellationToken).ConfigureAwait(false);

                await ExecuteNonQueryAsync(
                    connection,
                    transaction,
                    $"CREATE TEMP TABLE IF NOT EXISTS {opts.TemporaryBranchTableName} (branch_id uuid NOT NULL PRIMARY KEY) ON COMMIT DROP",
                    paramName: null,
                    paramValue: null,
                    cancellationToken).ConfigureAwait(false);

                // Truncate/clear any rows left from earlier calls in the same transaction or session
                await ExecuteNonQueryAsync(
                    connection,
                    transaction,
                    $"DELETE FROM {opts.TemporaryBranchTableName};",
                    paramName: null,
                    paramValue: null,
                    cancellationToken).ConfigureAwait(false);

                var branchArrayLiteral = $"{{{string.Join(",", context.AllowedBranchIds)}}}";
                await ExecuteNonQueryAsync(
                    connection,
                    transaction,
                    $"INSERT INTO {opts.TemporaryBranchTableName} (branch_id) SELECT unnest(@BranchIds::uuid[]) ON CONFLICT DO NOTHING",
                    "BranchIds",
                    branchArrayLiteral,
                    cancellationToken).ConfigureAwait(false);

                await ExecuteNonQueryAsync(
                    connection,
                    transaction,
                    $"SELECT set_config('{opts.UsingBranchTempTableSessionVariable}', 'true', true)",
                    paramName: null,
                    paramValue: null,
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var branchList = string.Join(",", context.AllowedBranchIds.Select(static b => b.ToString()));
                await ExecuteNonQueryAsync(
                    connection,
                    transaction,
                    $"SELECT set_config('{opts.BranchIdsSessionVariable}', @BranchIds, true)",
                    "BranchIds",
                    branchList,
                    cancellationToken).ConfigureAwait(false);

                await ExecuteNonQueryAsync(
                    connection,
                    transaction,
                    $"SELECT set_config('{opts.UsingBranchTempTableSessionVariable}', @UsingTempTable, true)",
                    "UsingTempTable",
                    "false",
                    cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            await ExecuteNonQueryAsync(
                connection,
                transaction,
                $"SELECT set_config('{opts.BranchIdsSessionVariable}', @BranchIds, true)",
                "BranchIds",
                string.Empty,
                cancellationToken).ConfigureAwait(false);

            await ExecuteNonQueryAsync(
                connection,
                transaction,
                $"SELECT set_config('{opts.UsingBranchTempTableSessionVariable}', @UsingTempTable, true)",
                "UsingTempTable",
                "false",
                cancellationToken).ConfigureAwait(false);
        }

        // 4. Statement Timeout (never round sub-second positive timeouts down to 0s infinite)
        if (opts.StatementTimeout > TimeSpan.Zero)
        {
            var formattedTimeout = FormatStatementTimeout(opts.StatementTimeout);
            await ExecuteNonQueryAsync(
                connection,
                transaction,
                "SELECT set_config('statement_timeout', @StatementTimeout, true)",
                "StatementTimeout",
                formattedTimeout,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Opens a new transaction on the PostgreSQL connection and establishes full organization RLS context atomically.
    /// </summary>
    /// <param name="connection">The database connection.</param>
    /// <param name="context">The resolved organization context.</param>
    /// <param name="isolationLevel">The transaction isolation level.</param>
    /// <param name="options">Optional custom RLS session variable options.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the opened transaction with RLS context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names or temporary table identifiers in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException">The branch count exceeds <see cref="OrganizationRlsOptions.MaxAllowedBranchIds"/> without temporary table fallback enabled.</exception>
    /// <exception cref="TenantNotFoundException"><paramref name="context"/> is unresolved or has an empty tenant identifier.</exception>
    public static async Task<DbTransaction> BeginEnterpriseTransactionAsync(
        this DbConnection connection,
        IOrganizationContext context,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        OrganizationRlsOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        // Stryker disable once statement : Guard clause defensively duplicated by SetOrganizationRlsContextAsync
        ArgumentNullException.ThrowIfNull(context);

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        var transaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);

        try
        {
            // Stryker disable once boolean : ConfigureAwait optimization
            await connection.SetOrganizationRlsContextAsync(transaction, context, options, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                // Stryker disable once boolean : ConfigureAwait optimization
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Preserve original exception if underlying connection died during rollback
            }
            finally
            {
                // Stryker disable once boolean : ConfigureAwait optimization
                await transaction.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }

        return transaction;
    }

    /// <summary>
    /// Establishes the full compound organization context (Tenant, Company, Branches, and optional timeout) in a SINGLE SQL roundtrip
    /// using transaction-local <c>set_config(..., true)</c> when the branch count is within <see cref="OrganizationRlsOptions.MaxAllowedBranchIds"/>.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The mandatory active database transaction.</param>
    /// <param name="context">The organization context containing hierarchy identifiers.</param>
    /// <param name="options">Optional custom RLS session variable options.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names or temporary table identifiers in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>, or the branch count exceeds <see cref="OrganizationRlsOptions.MaxAllowedBranchIds"/> without temporary table fallback enabled.</exception>
    /// <exception cref="TenantNotFoundException"><paramref name="context"/> is unresolved or has an empty tenant identifier.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern", Justification = "Session variable names come from server configuration and are validated by SafeIdentifierRegex; runtime values are parameterized.")]
    public static async Task SetOrganizationRlsContextBatchAsync(
        this DbConnection connection,
        DbTransaction transaction,
        IOrganizationContext context,
        OrganizationRlsOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(context);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "PostgreSQL RLS context must be established inside an active transaction (is_local = true) to prevent connection pool contamination.");
        }

        if (!context.IsResolved || context.Tenant is null || context.Tenant.Id.Value == Guid.Empty)
        {
            throw new TenantNotFoundException("Cannot establish PostgreSQL Organization RLS context because the tenant context is unresolved or empty.");
        }

        var opts = options ?? _defaultOptions;
        ValidateIdentifier(opts.TenantSessionVariable);
        ValidateIdentifier(opts.CompanySessionVariable);
        ValidateIdentifier(opts.AllBranchesSessionVariable);
        ValidateIdentifier(opts.BranchIdsSessionVariable);
        ValidateIdentifier(opts.UsingBranchTempTableSessionVariable);

        var allBranches = context.AllBranchesAllowed;
        if (!allBranches && context.AllowedBranchIds is not null && context.AllowedBranchIds.Count > opts.MaxAllowedBranchIds)
        {
            await connection.SetOrganizationRlsContextAsync(transaction, context, opts, cancellationToken).ConfigureAwait(false);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;

        var sb = new StringBuilder(320);

        sb.Append("SELECT set_config('").Append(opts.TenantSessionVariable).Append("', @TenantId, true)");
        AddStringParameter(command, "TenantId", context.Tenant.Id.Value.ToString());

        var companyVal = context.HasCompanyContext && context.CompanyId.HasValue && context.CompanyId.Value != Guid.Empty
            ? context.CompanyId.Value.ToString()
            : string.Empty;
        sb.Append(", set_config('").Append(opts.CompanySessionVariable).Append("', @CompanyId, true)");
        AddStringParameter(command, "CompanyId", companyVal);

        sb.Append(", set_config('").Append(opts.AllBranchesSessionVariable).Append("', @AllBranches, true)");
        AddStringParameter(command, "AllBranches", allBranches ? "true" : "false");

        var branchList = (!allBranches && context.AllowedBranchIds is not null && context.AllowedBranchIds.Count > 0)
            ? string.Join(",", context.AllowedBranchIds.Select(static b => b.ToString()))
            : string.Empty;
        sb.Append(", set_config('").Append(opts.BranchIdsSessionVariable).Append("', @BranchIds, true)");
        AddStringParameter(command, "BranchIds", branchList);

        sb.Append(", set_config('").Append(opts.UsingBranchTempTableSessionVariable).Append("', @UsingTempTable, true)");
        AddStringParameter(command, "UsingTempTable", "false");

        if (opts.StatementTimeout > TimeSpan.Zero)
        {
            sb.Append(", set_config('statement_timeout', @StatementTimeout, true)");
            AddStringParameter(command, "StatementTimeout", FormatStatementTimeout(opts.StatementTimeout));
        }

        sb.Append(';');
        command.CommandText = sb.ToString();

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string FormatStatementTimeout(TimeSpan timeout)
    {
        var totalMs = Math.Max(1L, (long)Math.Ceiling(timeout.TotalMilliseconds));
        if (totalMs % 1000L == 0L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{totalMs / 1000L}s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{totalMs}ms");
    }

    private static async Task ExecuteNonQueryAsync(
        DbConnection connection,
        DbTransaction transaction,
        string sql,
        string? paramName,
        string? paramValue,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;

        if (paramName is not null)
        {
            AddStringParameter(command, paramName, paramValue ?? string.Empty);
        }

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
