// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace EricksonLopez.MultiTenancy.SqlServer;

/// <summary>
/// Provides Microsoft SQL Server <c>SESSION_CONTEXT</c> and Row-Level Security (RLS) integration for multi-tenant data access.
/// Sets the tenant identifier in SQL Server's session context using <c>sp_set_session_context</c>, allowing Security Policies
/// (<c>FILTER PREDICATE</c> and <c>BLOCK PREDICATE</c>) and functions using <c>SESSION_CONTEXT(N'TenantId')</c> to enforce data isolation.
/// </summary>
/// <remarks>
/// <para>
/// Security model: SQL Server stores key-value pairs in session memory accessible via <c>SESSION_CONTEXT(N'key')</c>.
/// When combined with SQL Server Row-Level Security predicates, queries are automatically filtered at the database engine level.
/// Because <c>SESSION_CONTEXT</c> is connection-scoped rather than transaction-scoped, always prefer <see cref="BeginTenantTransactionAsync(DbConnection, ITenantContext, IsolationLevel, string, bool, CancellationToken)"/>
/// so the session key is automatically reset with <see cref="CancellationToken.None"/> upon commit, rollback, or disposal.
/// Example security predicate:
/// <code>
/// CREATE FUNCTION dbo.fn_tenant_security_predicate(@TenantId UNIQUEIDENTIFIER)
/// RETURNS TABLE
/// WITH SCHEMABINDING
/// AS
/// RETURN SELECT 1 AS fn_securitypredicate_result
/// WHERE @TenantId = CAST(SESSION_CONTEXT(N'TenantId') AS UNIQUEIDENTIFIER);
///
/// CREATE SECURITY POLICY dbo.TenantSecurityPolicy
/// ADD FILTER PREDICATE dbo.fn_tenant_security_predicate(TenantId) ON dbo.Invoices,
/// ADD BLOCK PREDICATE dbo.fn_tenant_security_predicate(TenantId) ON dbo.Invoices AFTER INSERT;
/// </code>
/// </para>
/// </remarks>
public static class SqlServerSessionContextExtensions
{
    /// <summary>
    /// Specifies the default SQL Server session context key used to store the tenant identifier.
    /// </summary>
    public const string DefaultTenantSessionKey = "TenantId";

    /// <summary>
    /// Establishes the tenant context in SQL Server's session context by executing <c>sp_set_session_context</c>.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The active SQL Server transaction.</param>
    /// <param name="tenantContext">The resolved tenant context containing the tenant identifier.</param>
    /// <param name="sessionKey">The session context key name. Defaults to <see cref="DefaultTenantSessionKey"/>.</param>
    /// <param name="readOnly">
    /// If <see langword="true"/>, the value cannot be modified again until the connection is closed.
    /// Use <see langword="false"/> when working with connection pools where the context must be reset upon completion.
    /// </param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sessionKey"/> is <see langword="null"/>, empty, or consists only of white-space characters.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in the current context or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    public static async Task SetTenantSessionContextAsync(
        this DbConnection connection,
        DbTransaction transaction,
        ITenantContext tenantContext,
        string sessionKey = DefaultTenantSessionKey,
        bool readOnly = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "Setting SQL Server session context requires an active transaction to prevent context leakage across connection pool reuse. " +
                "Call BeginTenantTransactionAsync() or BeginTransactionAsync() before calling SetTenantSessionContextAsync().");
        }

        if (string.IsNullOrWhiteSpace(sessionKey))
        {
            throw new ArgumentException("Session key name must not be null or whitespace.", nameof(sessionKey));
        }

        var tenant = tenantContext.RequiredTenant;
        var tenantIdValue = tenant.Id.Value;

        if (tenantIdValue == Guid.Empty)
        {
            throw new TenantNotFoundException("Tenant identifier is empty. Cannot establish SQL Server session context.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        const string sql = "EXEC sp_set_session_context @key = @Key, @value = @Value, @read_only = @ReadOnly;";

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = UnwrapTransactionForCommand(command, transaction);

        AddParameter(command, "Key", DbType.String, sessionKey);
        AddParameter(command, "Value", DbType.Guid, tenantIdValue);
        AddParameter(command, "ReadOnly", DbType.Int32, readOnly ? 1 : 0);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Establishes the tenant context in SQL Server's session context by executing <c>sp_set_session_context</c>.
    /// Provides strongly-typed <see cref="SqlConnection"/> support to eliminate ambiguity when multiple database provider packages are referenced.
    /// </summary>
    /// <param name="connection">The open SQL Server connection.</param>
    /// <param name="transaction">The active SQL Server transaction.</param>
    /// <param name="tenantContext">The resolved tenant context containing the tenant identifier.</param>
    /// <param name="sessionKey">The session context key name. Defaults to <see cref="DefaultTenantSessionKey"/>.</param>
    /// <param name="readOnly">Whether the key should be locked read-only for the connection lifetime.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sessionKey"/> is <see langword="null"/>, empty, or consists only of white-space characters.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in the current context or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    [ExcludeFromCodeCoverage(Justification = "Requires physical SQL Server connection for SqlConnection typed operations")]
    public static Task SetTenantSessionContextAsync(
        this SqlConnection connection,
        DbTransaction transaction,
        ITenantContext tenantContext,
        string sessionKey = DefaultTenantSessionKey,
        bool readOnly = false,
        CancellationToken cancellationToken = default)
    {
        return ((DbConnection)connection).SetTenantSessionContextAsync(transaction, tenantContext, sessionKey, readOnly, cancellationToken);
    }

    /// <summary>
    /// Resets the tenant session context key to <see langword="null"/> to prevent context leakage across connection pool reuse.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The optional active SQL Server transaction.</param>
    /// <param name="sessionKey">The session context key name. Defaults to <see cref="DefaultTenantSessionKey"/>.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sessionKey"/> is <see langword="null"/>, empty, or consists only of white-space characters.</exception>
    public static async Task ResetTenantSessionContextAsync(
        this DbConnection connection,
        DbTransaction? transaction = null,
        string sessionKey = DefaultTenantSessionKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (string.IsNullOrWhiteSpace(sessionKey))
        {
            throw new ArgumentException("Session key name must not be null or whitespace.", nameof(sessionKey));
        }

        cancellationToken.ThrowIfCancellationRequested();

        const string sql = "EXEC sp_set_session_context @key = @Key, @value = NULL, @read_only = 0;";

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = UnwrapTransactionForCommand(command, transaction);
        AddParameter(command, "Key", DbType.String, sessionKey);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Synchronously resets the tenant session context key to <see langword="null"/> to prevent context leakage across connection pool reuse.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The optional active SQL Server transaction.</param>
    /// <param name="sessionKey">The session context key name. Defaults to <see cref="DefaultTenantSessionKey"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sessionKey"/> is <see langword="null"/>, empty, or consists only of white-space characters.</exception>
    public static void ResetTenantSessionContext(
        this DbConnection connection,
        DbTransaction? transaction = null,
        string sessionKey = DefaultTenantSessionKey)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (string.IsNullOrWhiteSpace(sessionKey))
        {
            throw new ArgumentException("Session key name must not be null or whitespace.", nameof(sessionKey));
        }

        const string sql = "EXEC sp_set_session_context @key = @Key, @value = NULL, @read_only = 0;";

        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = UnwrapTransactionForCommand(command, transaction);
        AddParameter(command, "Key", DbType.String, sessionKey);

        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Opens a new transaction on the provided SQL Server connection and sets the tenant session context atomically.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="tenantContext">The resolved tenant context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="sessionKey">The session context key name.</param>
    /// <param name="readOnly">Must be <see langword="false"/> for pooled tenant transactions so the key can be reset upon completion.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation. The task result contains the started transaction with tenant context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="readOnly"/> is <see langword="true"/> or <paramref name="sessionKey"/> is invalid.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in <paramref name="tenantContext"/> or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    public static async Task<DbTransaction> BeginTenantTransactionAsync(
        this DbConnection connection,
        ITenantContext tenantContext,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        string sessionKey = DefaultTenantSessionKey,
        bool readOnly = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);

        if (readOnly)
        {
            throw new ArgumentException(
                "readOnly cannot be true on BeginTenantTransactionAsync because SQL Server locks @read_only = 1 session keys against reset upon transaction disposal.",
                nameof(readOnly));
        }

        if (string.IsNullOrWhiteSpace(sessionKey))
        {
            throw new ArgumentException("Session key name must not be null or whitespace.", nameof(sessionKey));
        }

        if (connection.State != ConnectionState.Open)
        {
            // Stryker disable once boolean
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        // Stryker disable once boolean
        var rawTransaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
        var transaction = new TenantSessionTransaction(
            rawTransaction,
            connection,
            conn => conn.ResetTenantSessionContextAsync(sessionKey: sessionKey, cancellationToken: CancellationToken.None),
            conn => conn.ResetTenantSessionContext(sessionKey: sessionKey));

        try
        {
            // Stryker disable once boolean
            await connection.SetTenantSessionContextAsync(transaction, tenantContext, sessionKey, readOnly: false, cancellationToken)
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
    /// Opens a new transaction on the provided SQL Server connection and sets the tenant session context atomically.
    /// Provides strongly-typed <see cref="SqlConnection"/> support to eliminate ambiguity when multiple database provider packages are referenced.
    /// </summary>
    /// <param name="connection">The <see cref="SqlConnection"/> database connection (opened automatically if not already open).</param>
    /// <param name="tenantContext">The resolved tenant context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="sessionKey">The session context key name.</param>
    /// <param name="readOnly">Must be <see langword="false"/> for pooled tenant transactions.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the started transaction with tenant context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="readOnly"/> is <see langword="true"/> or <paramref name="sessionKey"/> is invalid.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in <paramref name="tenantContext"/> or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    [ExcludeFromCodeCoverage(Justification = "Requires physical SQL Server connection for SqlConnection typed operations")]
    public static async Task<DbTransaction> BeginTenantTransactionAsync(
        this SqlConnection connection,
        ITenantContext tenantContext,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        string sessionKey = DefaultTenantSessionKey,
        bool readOnly = false,
        CancellationToken cancellationToken = default)
    {
        return await ((DbConnection)connection).BeginTenantTransactionAsync(tenantContext, isolationLevel, sessionKey, readOnly, cancellationToken).ConfigureAwait(false);
    }

    private static void AddParameter(DbCommand command, string name, DbType dbType, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    /// <summary>
    /// Unwraps the underlying provider <see cref="DbTransaction"/> from a session-scoped tenant transaction decorator
    /// so it can be assigned to concrete <see cref="SqlCommand"/> or Dapper commands while keeping the outer decorator
    /// responsible for <c>SESSION_CONTEXT</c> cleanup on commit, rollback, or disposal.
    /// </summary>
    /// <param name="transaction">The active tenant or provider transaction.</param>
    /// <returns>The underlying provider <see cref="DbTransaction"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public static DbTransaction UnwrapTenantTransaction(this DbTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction is TenantSessionTransaction sessionTransaction
            ? sessionTransaction.InnerTransaction
            : transaction;
    }

    private static DbTransaction? UnwrapTransactionForCommand(DbCommand command, DbTransaction? transaction) =>
        transaction is TenantSessionTransaction sessionTransaction && command is SqlCommand
            ? sessionTransaction.InnerTransaction
            : transaction;
}
