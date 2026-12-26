// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MySqlConnector;

namespace EricksonLopez.MultiTenancy.MariaDb;

/// <summary>
/// Provides MariaDB session variable and transaction-scoped context integration for multi-tenant data access.
/// Sets a connection/session user variable (e.g. <c>@app_tenant_id</c>) to allow multi-tenant views, stored routines,
/// triggers, and queries to enforce tenant boundaries in MariaDB.
/// </summary>
/// <remarks>
/// <para>
/// Security model: MariaDB supports session user variables with <c>@</c>.
/// Views and queries can filter against the variable:
/// <code>
/// CREATE VIEW v_orders AS
/// SELECT * FROM orders
/// WHERE tenant_id = @app_tenant_id;
/// </code>
/// </para>
/// <para>
/// Connection pooling notice: Because MariaDB user variables are connection-scoped, always prefer
/// <see cref="BeginTenantTransactionAsync"/> so the variable is automatically reset to <c>NULL</c> with
/// <see cref="CancellationToken.None"/> upon commit, rollback, or disposal.
/// </para>
/// </remarks>
public static partial class MariaDbTenantExtensions
{
    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]{0,63}$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SafeIdentifierRegex();

    /// <summary>
    /// Specifies the default MariaDB session variable name used to store the tenant identifier.
    /// </summary>
    public const string DefaultTenantVariableName = "app_tenant_id";

    /// <summary>
    /// Establishes the tenant context in MariaDB by setting a session user variable.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The active MariaDB transaction.</param>
    /// <param name="tenantContext">The resolved tenant context containing the tenant identifier.</param>
    /// <param name="variableName">The user variable name (without the '@' prefix). Defaults to <see cref="DefaultTenantVariableName"/>.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="variableName"/> is <see langword="null"/>, empty, or contains invalid characters.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in the current context or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern and can lead to SQL injection vulnerabilities", Justification = "Variable name is validated against strict identifier regex and cannot be parameterized in MariaDB SET statement syntax; the value is safely parameterized via @Value.")]
    public static async Task SetTenantSessionVariableAsync(
        this DbConnection connection,
        DbTransaction transaction,
        ITenantContext tenantContext,
        string variableName = DefaultTenantVariableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "Setting MariaDB session variable requires an active transaction to prevent context leakage across connection pool reuse. " +
                "Call BeginTenantTransactionAsync() or BeginTransactionAsync() before calling SetTenantSessionVariableAsync().");
        }

        var cleanVarName = ValidateAndNormalizeVariableName(variableName);

        var tenant = tenantContext.RequiredTenant;
        var tenantIdValue = tenant.Id.Value;

        if (tenantIdValue == Guid.Empty)
        {
            throw new TenantNotFoundException("Tenant identifier is empty. Cannot establish MariaDB tenant session variable.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var sql = $"SET @{cleanVarName} = @Value;";

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = UnwrapTransactionForCommand(command, transaction);

        var valueParam = command.CreateParameter();
        valueParam.ParameterName = "Value";
        valueParam.DbType = DbType.String;
        valueParam.Value = tenantIdValue.ToString();
        command.Parameters.Add(valueParam);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Resets the MariaDB tenant user variable to <see langword="null"/> to prevent context leakage across connection pool reuse.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The optional active MariaDB transaction.</param>
    /// <param name="variableName">The user variable name (without the '@' prefix). Defaults to <see cref="DefaultTenantVariableName"/>.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="variableName"/> is <see langword="null"/>, empty, or contains invalid characters.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern and can lead to SQL injection vulnerabilities", Justification = "Variable name is validated against strict identifier regex and cannot be parameterized in MariaDB SET statement syntax; the value is set to literal NULL.")]
    public static async Task ResetTenantSessionVariableAsync(
        this DbConnection connection,
        DbTransaction? transaction = null,
        string variableName = DefaultTenantVariableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var cleanVarName = ValidateAndNormalizeVariableName(variableName);

        cancellationToken.ThrowIfCancellationRequested();

        var sql = $"SET @{cleanVarName} = NULL;";

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = UnwrapTransactionForCommand(command, transaction);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Synchronously resets the MariaDB user variable holding the tenant identifier to <c>NULL</c> to prevent context leakage across connection pool reuse.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The optional active MariaDB transaction.</param>
    /// <param name="variableName">The user variable name (without the '@' prefix). Defaults to <see cref="DefaultTenantVariableName"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="variableName"/> is <see langword="null"/>, empty, or contains invalid characters.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern and can lead to SQL injection vulnerabilities", Justification = "Variable name is validated against strict identifier regex and cannot be parameterized in MariaDB SET statement syntax; the value is set to literal NULL.")]
    public static void ResetTenantSessionVariable(
        this DbConnection connection,
        DbTransaction? transaction = null,
        string variableName = DefaultTenantVariableName)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var cleanVarName = ValidateAndNormalizeVariableName(variableName);

        var sql = $"SET @{cleanVarName} = NULL;";

        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = UnwrapTransactionForCommand(command, transaction);

        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Opens a new transaction on the provided MariaDB connection and sets the tenant session variable atomically.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="tenantContext">The resolved tenant context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="variableName">The user variable name (without the '@' prefix).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation. The task result contains the started transaction with tenant context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="variableName"/> is invalid.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in <paramref name="tenantContext"/> or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    public static async Task<DbTransaction> BeginTenantTransactionAsync(
        this DbConnection connection,
        ITenantContext tenantContext,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        string variableName = DefaultTenantVariableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);
        _ = ValidateAndNormalizeVariableName(variableName);

        if (connection.State != ConnectionState.Open)
        {
            // Stryker disable once boolean
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        // Stryker disable once boolean
        var rawTransaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
        var transaction = new MariaDbTenantSessionTransaction(
            rawTransaction,
            connection,
            conn => conn.ResetTenantSessionVariableAsync(variableName: variableName, cancellationToken: CancellationToken.None),
            conn => conn.ResetTenantSessionVariable(variableName: variableName));

        try
        {
            // Stryker disable once boolean
            await connection.SetTenantSessionVariableAsync(transaction, tenantContext, variableName, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            try
            {
                // Stryker disable once boolean
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Ignore rollback exceptions if the connection is already dead
            }
            finally
            {
                // Stryker disable once boolean
                await transaction.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }

        return transaction;
    }

    private static string ValidateAndNormalizeVariableName(string variableName)
    {
        if (string.IsNullOrWhiteSpace(variableName))
        {
            throw new ArgumentException("Variable name must not be null or whitespace.", nameof(variableName));
        }

        var cleanVarName = variableName.TrimStart('@');
        // Stryker disable once string : Parameter validation error message
        if (string.IsNullOrWhiteSpace(cleanVarName) || !SafeIdentifierRegex().IsMatch(cleanVarName))
        {
            throw new ArgumentException(
                $"Invalid MariaDB variable name: '{variableName}'. Only ASCII letters, digits, and underscores (starting with a letter or underscore, max 64 characters) are permitted.",
                nameof(variableName));
        }

        return cleanVarName;
    }

    /// <summary>
    /// Unwraps the underlying provider <see cref="DbTransaction"/> from a session-scoped tenant transaction decorator
    /// so it can be assigned to concrete <see cref="MySqlCommand"/> or Dapper commands while keeping the outer decorator
    /// responsible for <c>@app_tenant_id</c> cleanup on commit, rollback, or disposal.
    /// </summary>
    /// <param name="transaction">The active tenant or provider transaction.</param>
    /// <returns>The underlying provider <see cref="DbTransaction"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public static DbTransaction UnwrapTenantTransaction(this DbTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction is MariaDbTenantSessionTransaction wrapper
            ? wrapper.InnerTransaction
            : transaction;
    }

    private static DbTransaction? UnwrapTransactionForCommand(DbCommand command, DbTransaction? transaction) =>
        transaction is MariaDbTenantSessionTransaction wrapper && command is MySqlCommand
            ? wrapper.InnerTransaction
            : transaction;
}
