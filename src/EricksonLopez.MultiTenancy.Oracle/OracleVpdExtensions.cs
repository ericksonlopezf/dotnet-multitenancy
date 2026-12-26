// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Oracle.ManagedDataAccess.Client;

namespace EricksonLopez.MultiTenancy.Oracle;

/// <summary>
/// Provides Oracle Virtual Private Database (VPD) and Fine-Grained Access Control (FGAC) integration for multi-tenant data access.
/// Sets the client identifier via <c>DBMS_SESSION.SET_IDENTIFIER</c> and <c>ClientId</c>, enabling
/// Oracle Row-Level Security policies (<c>DBMS_RLS.ADD_POLICY</c>) referencing <c>SYS_CONTEXT('USERENV', 'CLIENT_IDENTIFIER')</c>
/// to enforce data isolation at the database kernel level.
/// </summary>
/// <remarks>
/// <para>
/// Security model: Oracle VPD attaches a policy function to tables/views. Because <c>CLIENT_IDENTIFIER</c> is session-scoped,
/// always prefer <see cref="BeginTenantTransactionAsync(DbConnection, ITenantContext, IsolationLevel, bool, CancellationToken)"/>
/// so the identifier is cleared with <see cref="CancellationToken.None"/> upon commit, rollback, or disposal:
/// <code>
/// CREATE OR REPLACE FUNCTION get_tenant_predicate(p_schema VARCHAR2, p_obj VARCHAR2)
/// RETURN VARCHAR2 AS
/// BEGIN
///   RETURN 'tenant_id = SYS_CONTEXT(''USERENV'', ''CLIENT_IDENTIFIER'')';
/// END;
/// /
///
/// BEGIN
///   DBMS_RLS.ADD_POLICY(
///     object_name => 'INVOICES',
///     policy_name => 'TENANT_ISOLATION_POLICY',
///     policy_function => 'GET_TENANT_PREDICATE',
///     statement_types => 'SELECT,INSERT,UPDATE,DELETE'
///   );
/// END;
/// /
/// </code>
/// </para>
/// </remarks>
public static class OracleVpdExtensions
{
    /// <summary>
    /// Specifies the maximum UTF-8 byte length permitted by Oracle <c>DBMS_SESSION.SET_IDENTIFIER</c> (<c>CLIENT_IDENTIFIER</c>).
    /// </summary>
    public const int MaxClientIdentifierBytes = 64;

    /// <summary>
    /// Establishes the tenant context in Oracle using <c>DBMS_SESSION.SET_IDENTIFIER</c> and <c>ClientId</c>.
    /// </summary>
    /// <typeparam name="TConnection">The concrete connection type preserving public properties under trimming.</typeparam>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The active Oracle transaction.</param>
    /// <param name="tenantContext">The resolved tenant context containing the tenant identifier.</param>
    /// <param name="setClientIdProperty">
    /// If <see langword="true"/>, also assigns <c>ClientId</c> on the connection object (default: <see langword="true"/>).
    /// </param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in the current context or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    public static async Task SetTenantVpdContextAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TConnection>(
        this TConnection connection,
        DbTransaction transaction,
        ITenantContext tenantContext,
        bool setClientIdProperty = true,
        CancellationToken cancellationToken = default)
        where TConnection : DbConnection
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "Setting Oracle VPD context requires an active transaction to prevent context leakage across connection pool reuse. " +
                "Call BeginTenantTransactionAsync() or BeginTransactionAsync() before calling SetTenantVpdContextAsync().");
        }

        var tenant = tenantContext.RequiredTenant;
        var tenantIdValue = tenant.Id.Value;

        if (tenantIdValue == Guid.Empty)
        {
            throw new TenantNotFoundException("Tenant identifier is empty. Cannot establish Oracle VPD tenant context.");
        }

        var tenantIdStr = tenantIdValue.ToString();
        ValidateClientIdentifierLength(tenantIdStr, nameof(tenantContext));

        cancellationToken.ThrowIfCancellationRequested();

        await ExecuteSetIdentifierCommandAsync(connection, transaction, tenantIdStr, cancellationToken).ConfigureAwait(false);

        if (setClientIdProperty)
        {
            SetClientIdViaReflection(typeof(TConnection), connection, tenantIdStr);
        }
    }

    /// <summary>
    /// Establishes the tenant context in Oracle using <c>DBMS_SESSION.SET_IDENTIFIER</c> and <c>ClientId</c>.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The active Oracle transaction.</param>
    /// <param name="tenantContext">The resolved tenant context containing the tenant identifier.</param>
    /// <param name="setClientIdProperty">
    /// If <see langword="true"/>, also assigns <c>ClientId</c> on the connection object (default: <see langword="true"/>).
    /// </param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in the current context or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    public static async Task SetTenantVpdContextAsync(
        this DbConnection connection,
        DbTransaction transaction,
        ITenantContext tenantContext,
        bool setClientIdProperty = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "Setting Oracle VPD context requires an active transaction to prevent context leakage across connection pool reuse. " +
                "Call BeginTenantTransactionAsync() or BeginTransactionAsync() before calling SetTenantVpdContextAsync().");
        }

        var tenant = tenantContext.RequiredTenant;
        var tenantIdValue = tenant.Id.Value;

        if (tenantIdValue == Guid.Empty)
        {
            throw new TenantNotFoundException("Tenant identifier is empty. Cannot establish Oracle VPD tenant context.");
        }

        var tenantIdStr = tenantIdValue.ToString();
        ValidateClientIdentifierLength(tenantIdStr, nameof(tenantContext));

        cancellationToken.ThrowIfCancellationRequested();

        await ExecuteSetIdentifierCommandAsync(connection, transaction, tenantIdStr, cancellationToken).ConfigureAwait(false);

        if (setClientIdProperty)
        {
            SetClientIdInternal(connection, tenantIdStr);
        }
    }

    /// <summary>
    /// Establishes a custom composite client identifier (up to <see cref="MaxClientIdentifierBytes"/> UTF-8 bytes) in Oracle VPD.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The active Oracle transaction.</param>
    /// <param name="clientIdentifier">The non-empty client identifier (maximum 64 UTF-8 bytes).</param>
    /// <param name="setClientIdProperty">If <see langword="true"/>, also assigns <c>ClientId</c> on the connection object.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="clientIdentifier"/> is <see langword="null"/>, whitespace, or exceeds <see cref="MaxClientIdentifierBytes"/> UTF-8 bytes.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public static async Task SetTenantVpdIdentifierAsync(
        this DbConnection connection,
        DbTransaction transaction,
        string clientIdentifier,
        bool setClientIdProperty = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "Setting Oracle VPD context requires an active transaction to prevent context leakage across connection pool reuse. " +
                "Call BeginTenantTransactionAsync() or BeginTransactionAsync() before calling SetTenantVpdIdentifierAsync().");
        }

        ValidateClientIdentifierLength(clientIdentifier, nameof(clientIdentifier));

        cancellationToken.ThrowIfCancellationRequested();

        await ExecuteSetIdentifierCommandAsync(connection, transaction, clientIdentifier, cancellationToken).ConfigureAwait(false);

        if (setClientIdProperty)
        {
            SetClientIdInternal(connection, clientIdentifier);
        }
    }

    /// <summary>
    /// Clears the Oracle client identifier using <c>DBMS_SESSION.CLEAR_IDENTIFIER</c> and resets <c>ClientId</c>
    /// to prevent context leakage across connection pool reuse.
    /// </summary>
    /// <typeparam name="TConnection">The concrete connection type preserving public properties under trimming.</typeparam>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The optional active Oracle transaction.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    public static async Task ResetTenantVpdContextAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TConnection>(
        this TConnection connection,
        DbTransaction? transaction = null,
        CancellationToken cancellationToken = default)
        where TConnection : DbConnection
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();

        await ExecuteClearIdentifierCommandAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        SetClientIdViaReflection(typeof(TConnection), connection, string.Empty);
    }

    /// <summary>
    /// Clears the Oracle client identifier using <c>DBMS_SESSION.CLEAR_IDENTIFIER</c> and resets <c>ClientId</c>
    /// to prevent context leakage across connection pool reuse.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The optional active Oracle transaction.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    public static async Task ResetTenantVpdContextAsync(
        this DbConnection connection,
        DbTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();

        await ExecuteClearIdentifierCommandAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        SetClientIdInternal(connection, string.Empty);
    }

    /// <summary>
    /// Synchronously resets the tenant Oracle VPD context and clears the client identifier session state.
    /// </summary>
    /// <typeparam name="TConnection">The concrete connection type preserving public properties under trimming.</typeparam>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The optional active Oracle transaction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    public static void ResetTenantVpdContext<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TConnection>(
        this TConnection connection,
        DbTransaction? transaction = null)
        where TConnection : DbConnection
    {
        ArgumentNullException.ThrowIfNull(connection);

        ExecuteClearIdentifierCommandSync(connection, transaction);
        SetClientIdViaReflection(typeof(TConnection), connection, string.Empty);
    }

    /// <summary>
    /// Synchronously resets the tenant Oracle VPD context and clears the client identifier session state.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The optional active Oracle transaction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    public static void ResetTenantVpdContext(
        this DbConnection connection,
        DbTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);

        ExecuteClearIdentifierCommandSync(connection, transaction);
        SetClientIdInternal(connection, string.Empty);
    }

    /// <summary>
    /// Opens a new transaction on the provided Oracle connection and sets the tenant VPD context atomically.
    /// </summary>
    /// <typeparam name="TConnection">The concrete connection type preserving public properties under trimming.</typeparam>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="tenantContext">The resolved tenant context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="setClientIdProperty">Whether to assign <c>ClientId</c> on the connection object.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation. The task result contains the started transaction with tenant context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in <paramref name="tenantContext"/> or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    public static Task<DbTransaction> BeginTenantTransactionAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TConnection>(
        this TConnection connection,
        ITenantContext tenantContext,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        bool setClientIdProperty = true,
        CancellationToken cancellationToken = default)
        where TConnection : DbConnection
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);

        return BeginTenantTransactionCoreAsync(
            connection,
            isolationLevel,
            tx => connection.SetTenantVpdContextAsync<TConnection>(tx, tenantContext, setClientIdProperty, cancellationToken),
            _ => connection.ResetTenantVpdContextAsync<TConnection>(cancellationToken: CancellationToken.None),
            _ => connection.ResetTenantVpdContext<TConnection>(),
            cancellationToken);
    }

    /// <summary>
    /// Opens a new transaction on the provided Oracle connection and sets the tenant VPD context atomically.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="tenantContext">The resolved tenant context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="setClientIdProperty">Whether to assign <c>ClientId</c> on the connection object.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation. The task result contains the started transaction with tenant context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in <paramref name="tenantContext"/> or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    public static Task<DbTransaction> BeginTenantTransactionAsync(
        this DbConnection connection,
        ITenantContext tenantContext,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        bool setClientIdProperty = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);

        return BeginTenantTransactionCoreAsync(
            connection,
            isolationLevel,
            tx => connection.SetTenantVpdContextAsync(tx, tenantContext, setClientIdProperty, cancellationToken),
            conn => conn.ResetTenantVpdContextAsync(cancellationToken: CancellationToken.None),
            conn => conn.ResetTenantVpdContext(),
            cancellationToken);
    }

    private static async Task<DbTransaction> BeginTenantTransactionCoreAsync(
        DbConnection connection,
        IsolationLevel isolationLevel,
        Func<DbTransaction, Task> setContextAsync,
        Func<DbConnection, Task> asyncResetAction,
        Action<DbConnection> syncResetAction,
        CancellationToken cancellationToken)
    {
        if (connection.State != ConnectionState.Open)
        {
            // Stryker disable once boolean
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        // Stryker disable once boolean
        var rawTransaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
        var transaction = new OracleTenantSessionTransaction(
            rawTransaction,
            connection,
            asyncResetAction,
            syncResetAction);

        try
        {
            // Stryker disable once boolean
            await setContextAsync(transaction).ConfigureAwait(false);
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

    internal static void ValidateClientIdentifierLength(string clientIdentifier, string argumentName)
    {
        if (string.IsNullOrWhiteSpace(clientIdentifier))
        {
            throw new ArgumentException("Oracle CLIENT_IDENTIFIER must not be null or whitespace.", argumentName);
        }

        var byteCount = Encoding.UTF8.GetByteCount(clientIdentifier);
        if (byteCount > MaxClientIdentifierBytes)
        {
            throw new ArgumentException(
                $"Oracle CLIENT_IDENTIFIER UTF-8 byte length ({byteCount}) exceeds the {MaxClientIdentifierBytes}-byte limit of DBMS_SESSION.SET_IDENTIFIER.",
                argumentName);
        }
    }

    private static async Task ExecuteSetIdentifierCommandAsync(
        DbConnection connection,
        DbTransaction transaction,
        string identifier,
        CancellationToken cancellationToken)
    {
        const string sql = "BEGIN DBMS_SESSION.SET_IDENTIFIER(:tenantId); END;";

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;

        var parameter = command.CreateParameter();
        parameter.ParameterName = "tenantId";
        parameter.DbType = DbType.String;
        parameter.Value = identifier;
        command.Parameters.Add(parameter);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ExecuteClearIdentifierCommandAsync(
        DbConnection connection,
        DbTransaction? transaction,
        CancellationToken cancellationToken)
    {
        const string sql = "BEGIN DBMS_SESSION.CLEAR_IDENTIFIER; END;";

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void ExecuteClearIdentifierCommandSync(
        DbConnection connection,
        DbTransaction? transaction)
    {
        const string sql = "BEGIN DBMS_SESSION.CLEAR_IDENTIFIER; END;";

        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;

        command.ExecuteNonQuery();
    }

    private static void SetClientIdInternal(DbConnection connection, string? clientId)
    {
        SetClientIdViaReflectionFallback(connection, clientId ?? string.Empty);
    }

    [UnconditionalSuppressMessage("ReflectionAnalysis", "IL2072:UnrecognizedReflectionPattern",
        Justification = "Inspecting ClientId dynamically on DbConnection wrapper types when concrete OracleConnection is unavailable. Native AOT callers should use the generic overload.")]
    private static void SetClientIdViaReflectionFallback(DbConnection connection, string clientId)
    {
        SetClientIdViaReflection(connection.GetType(), connection, clientId);
    }

    private static void SetClientIdViaReflection(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type connectionType,
        DbConnection connection,
        string clientId)
    {
        var property = connectionType.GetProperty("ClientId", BindingFlags.Public | BindingFlags.Instance);
        if (property != null && property.CanWrite)
        {
            property.SetValue(connection, clientId);
        }
    }

    /// <summary>
    /// Unwraps the underlying provider <see cref="DbTransaction"/> from a session-scoped tenant transaction decorator
    /// so it can be assigned to concrete <see cref="OracleCommand"/> or Dapper commands while keeping the outer decorator
    /// responsible for <c>CLIENT_IDENTIFIER</c> cleanup on commit, rollback, or disposal.
    /// </summary>
    /// <param name="transaction">The active tenant or provider transaction.</param>
    /// <returns>The underlying provider <see cref="DbTransaction"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public static DbTransaction UnwrapTenantTransaction(this DbTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction is OracleTenantSessionTransaction wrapper
            ? wrapper.InnerTransaction
            : transaction;
    }
}
