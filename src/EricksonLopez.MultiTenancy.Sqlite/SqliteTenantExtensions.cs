// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace EricksonLopez.MultiTenancy.Sqlite;

/// <summary>
/// Provides SQLite-specific multi-tenant connection and transaction utilities.
/// Supports both database-per-tenant file isolation and connection-scoped temporary table isolation.
/// </summary>
public static class SqliteTenantExtensions
{
    private const string _dropTempTenantTableSql = "DROP TABLE IF EXISTS temp._current_tenant;";

    /// <summary>
    /// Establishes the tenant context in a shared SQLite connection by populating a temporary table (<c>_current_tenant</c>).
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="tenantContext">The resolved tenant context containing the tenant identifier.</param>
    /// <param name="transaction">The optional active SQLite transaction.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in the current context or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    public static async Task SetTenantContextAsync(
        this DbConnection connection,
        ITenantContext tenantContext,
        DbTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);

        var tenant = tenantContext.RequiredTenant;
        var tenantIdValue = tenant.Id.Value;

        if (tenantIdValue == Guid.Empty)
        {
            throw new TenantNotFoundException("Tenant identifier is empty. Cannot establish SQLite tenant context.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        const string sql =
            "CREATE TEMP TABLE IF NOT EXISTS _current_tenant (tenant_id TEXT PRIMARY KEY); " +
            "DELETE FROM _current_tenant; " +
            "INSERT INTO _current_tenant (tenant_id) VALUES (@TenantId);";

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = UnwrapTransactionForCommand(command, transaction);

        var parameter = command.CreateParameter();
        parameter.ParameterName = "TenantId";
        parameter.DbType = DbType.String;
        parameter.Value = tenantIdValue.ToString();
        command.Parameters.Add(parameter);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Drops the temporary tenant table (<c>temp._current_tenant</c>) on a shared SQLite connection.
    /// Safe to execute idempotently even on fresh connections where the temporary table was never created.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The optional active SQLite transaction.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    public static async Task ResetTenantContextAsync(
        this DbConnection connection,
        DbTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();

        await using var command = connection.CreateCommand();
        command.CommandText = _dropTempTenantTableSql;
        command.CommandType = CommandType.Text;
        command.Transaction = UnwrapTransactionForCommand(command, transaction);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Synchronously drops the temporary tenant table (<c>temp._current_tenant</c>) on a shared SQLite connection.
    /// Safe to execute idempotently even on fresh connections where the temporary table was never created.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The optional active SQLite transaction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    public static void ResetTenantContext(
        this DbConnection connection,
        DbTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);

        using var command = connection.CreateCommand();
        command.CommandText = _dropTempTenantTableSql;
        command.CommandType = CommandType.Text;
        command.Transaction = UnwrapTransactionForCommand(command, transaction);

        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Opens a new transaction on the provided SQLite connection and sets the tenant context atomically,
    /// returning a <see cref="SqliteTenantSessionTransaction"/> that drops <c>temp._current_tenant</c> upon commit, rollback, or disposal.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="tenantContext">The resolved tenant context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation. The task result contains the started transaction with tenant context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in <paramref name="tenantContext"/> or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    public static async Task<DbTransaction> BeginTenantTransactionAsync(
        this DbConnection connection,
        ITenantContext tenantContext,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);

        if (connection.State != ConnectionState.Open)
        {
            // Stryker disable once boolean
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        // Stryker disable once boolean
        var rawTransaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
        var transaction = new SqliteTenantSessionTransaction(
            rawTransaction,
            connection,
            conn => conn.ResetTenantContextAsync(cancellationToken: CancellationToken.None),
            conn => conn.ResetTenantContext());

        try
        {
            // Stryker disable once boolean
            await connection.SetTenantContextAsync(tenantContext, transaction, cancellationToken)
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

    /// <summary>
    /// Unwraps the underlying provider <see cref="DbTransaction"/> from a <see cref="SqliteTenantSessionTransaction"/>
    /// so it can be assigned to concrete <see cref="SqliteCommand"/> or Dapper commands while keeping the outer decorator
    /// responsible for dropping <c>temp._current_tenant</c> on commit, rollback, or disposal.
    /// </summary>
    /// <param name="transaction">The active tenant or provider transaction.</param>
    /// <returns>The underlying provider <see cref="DbTransaction"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public static DbTransaction UnwrapTenantTransaction(this DbTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction is SqliteTenantSessionTransaction sessionTransaction
            ? sessionTransaction.InnerTransaction
            : transaction;
    }

    private static DbTransaction? UnwrapTransactionForCommand(DbCommand command, DbTransaction? transaction)
    {
        if (transaction is SqliteTenantSessionTransaction sessionTransaction && command is SqliteCommand)
        {
            return sessionTransaction.InnerTransaction;
        }

        return transaction;
    }
}
