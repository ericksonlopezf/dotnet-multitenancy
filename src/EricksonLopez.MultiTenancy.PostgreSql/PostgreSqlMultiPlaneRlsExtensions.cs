// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Provides zero-pool-contamination, single-roundtrip PostgreSQL 16+ Row Level Security (RLS) transaction initialization
/// across <see cref="ExecutionPlane"/> topologies (<c>CONTROL</c>, <c>TENANT</c>, <c>M2M</c>, <c>BOOTSTRAP</c>).
/// Strictly enforces transaction-scoped <c>set_config(..., true)</c> inside an active <see cref="DbTransaction"/>.
/// </summary>
public static partial class PostgreSqlMultiPlaneRlsExtensions
{
    private static readonly PostgreSqlMultiPlaneRlsOptions _defaultOptions = MultiPlaneRlsWireContext._defaultOptions;

    /// <summary>
    /// Applies the 5 canonical multi-plane RLS GUC variables (<c>plane</c>, <c>tenant_id</c>, <c>company_id</c>, <c>user_id</c>, <c>service_principal_id</c>)
    /// plus transaction-local timeouts onto an active write transaction in a single roundtrip using <c>set_config(..., true)</c>.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The mandatory active database transaction.</param>
    /// <param name="context">The active multi-plane execution context, or <see langword="null"/> for unauthenticated pre-auth queries.</param>
    /// <param name="explicitTenantId">An optional explicit tenant UUID override.</param>
    /// <param name="explicitCompanyId">An optional explicit company UUID override.</param>
    /// <param name="options">Optional GUC variable names, holding requirements, and timeout configuration.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> isolation invariants.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    public static Task ApplyMultiPlaneWriteRlsAsync(
        this DbConnection connection,
        DbTransaction transaction,
        IMultiPlaneContext? context,
        Guid? explicitTenantId = null,
        Guid? explicitCompanyId = null,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ApplyInternalAsync(
            connection,
            transaction,
            context,
            explicitTenantId,
            explicitCompanyId,
            readOnly: false,
            options,
            cancellationToken);

    /// <summary>
    /// Applies <c>SET TRANSACTION READ ONLY;</c> together with the 5 canonical multi-plane RLS GUC variables
    /// and transaction-local timeouts onto an active transaction in a single roundtrip using <c>set_config(..., true)</c>.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The mandatory active database transaction.</param>
    /// <param name="context">The active multi-plane execution context, or <see langword="null"/> for unauthenticated pre-auth queries.</param>
    /// <param name="options">Optional GUC variable names, holding requirements, and timeout configuration.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> isolation invariants.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    public static Task ApplyMultiPlaneReadOnlyRlsAsync(
        this DbConnection connection,
        DbTransaction transaction,
        IMultiPlaneContext? context,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ApplyInternalAsync(
            connection,
            transaction,
            context,
            explicitTenantId: null,
            explicitCompanyId: null,
            readOnly: true,
            options,
            cancellationToken);

    /// <summary>
    /// Opens the connection if needed, begins a new write transaction, and atomically initializes multi-plane RLS GUCs.
    /// Rolls back and disposes the transaction automatically if initialization fails.
    /// </summary>
    /// <param name="connection">The database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="options">Optional GUC variable names, holding requirements, and timeout configuration.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the initialized write <see cref="DbTransaction"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> isolation invariants.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    public static Task<DbTransaction> BeginMultiPlaneWriteTransactionAsync(
        this DbConnection connection,
        IMultiPlaneContext? context,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default) =>
        BeginTransactionInternalAsync(connection, context, isolationLevel, readOnly: false, options, cancellationToken);

    /// <summary>
    /// Opens the connection if needed, begins a new read-only transaction (<c>SET TRANSACTION READ ONLY</c>),
    /// and atomically initializes multi-plane RLS GUCs. Rolls back and disposes the transaction automatically if initialization fails.
    /// </summary>
    /// <param name="connection">The database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="options">Optional GUC variable names, holding requirements, and timeout configuration.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the initialized read-only <see cref="DbTransaction"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> isolation invariants.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    public static Task<DbTransaction> BeginMultiPlaneReadOnlyTransactionAsync(
        this DbConnection connection,
        IMultiPlaneContext? context,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default) =>
        BeginTransactionInternalAsync(connection, context, isolationLevel, readOnly: true, options, cancellationToken);

    /// <summary>
    /// Strongly-typed <see cref="NpgsqlConnection"/> overload for <see cref="ApplyMultiPlaneWriteRlsAsync(DbConnection, DbTransaction, IMultiPlaneContext?, Guid?, Guid?, PostgreSqlMultiPlaneRlsOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="connection">The open Npgsql database connection.</param>
    /// <param name="transaction">The mandatory active Npgsql transaction.</param>
    /// <param name="context">The active multi-plane execution context, or <see langword="null"/> for unauthenticated pre-auth queries.</param>
    /// <param name="explicitTenantId">An optional explicit tenant UUID override.</param>
    /// <param name="explicitCompanyId">An optional explicit company UUID override.</param>
    /// <param name="options">Optional GUC variable names, holding requirements, and timeout configuration.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> isolation invariants.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    [ExcludeFromCodeCoverage(Justification = "Strongly-typed Npgsql forwarding wrapper over DbConnection implementation.")]
    public static Task ApplyMultiPlaneWriteRlsAsync(
        this NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IMultiPlaneContext? context,
        Guid? explicitTenantId = null,
        Guid? explicitCompanyId = null,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ((DbConnection)connection).ApplyMultiPlaneWriteRlsAsync(
            transaction,
            context,
            explicitTenantId,
            explicitCompanyId,
            options,
            cancellationToken);

    /// <summary>
    /// Strongly-typed <see cref="NpgsqlConnection"/> overload for <see cref="ApplyMultiPlaneReadOnlyRlsAsync(DbConnection, DbTransaction, IMultiPlaneContext?, PostgreSqlMultiPlaneRlsOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="connection">The open Npgsql database connection.</param>
    /// <param name="transaction">The mandatory active Npgsql transaction.</param>
    /// <param name="context">The active multi-plane execution context, or <see langword="null"/> for unauthenticated pre-auth queries.</param>
    /// <param name="options">Optional GUC variable names, holding requirements, and timeout configuration.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> isolation invariants.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    [ExcludeFromCodeCoverage(Justification = "Strongly-typed Npgsql forwarding wrapper over DbConnection implementation.")]
    public static Task ApplyMultiPlaneReadOnlyRlsAsync(
        this NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IMultiPlaneContext? context,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ((DbConnection)connection).ApplyMultiPlaneReadOnlyRlsAsync(
            transaction,
            context,
            options,
            cancellationToken);

    /// <summary>
    /// Strongly-typed <see cref="NpgsqlConnection"/> overload for <see cref="BeginMultiPlaneWriteTransactionAsync(DbConnection, IMultiPlaneContext?, IsolationLevel, PostgreSqlMultiPlaneRlsOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="connection">The Npgsql database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="options">Optional GUC variable names, holding requirements, and timeout configuration.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the initialized write <see cref="NpgsqlTransaction"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> isolation invariants.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    [ExcludeFromCodeCoverage(Justification = "Strongly-typed Npgsql forwarding wrapper over DbConnection implementation.")]
    public static async Task<NpgsqlTransaction> BeginMultiPlaneWriteTransactionAsync(
        this NpgsqlConnection connection,
        IMultiPlaneContext? context,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var tx = await ((DbConnection)connection).BeginMultiPlaneWriteTransactionAsync(
            context,
            isolationLevel,
            options,
            cancellationToken).ConfigureAwait(false);
        return (NpgsqlTransaction)tx;
    }

    /// <summary>
    /// Strongly-typed <see cref="NpgsqlConnection"/> overload for <see cref="BeginMultiPlaneReadOnlyTransactionAsync(DbConnection, IMultiPlaneContext?, IsolationLevel, PostgreSqlMultiPlaneRlsOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="connection">The Npgsql database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="options">Optional GUC variable names, holding requirements, and timeout configuration.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the initialized read-only <see cref="NpgsqlTransaction"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more configured GUC variable names in <paramref name="options"/> are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> isolation invariants.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="IMultiPlaneContext.Plane"/> on <paramref name="context"/> is not a defined <see cref="ExecutionPlane"/> value.</exception>
    [ExcludeFromCodeCoverage(Justification = "Strongly-typed Npgsql forwarding wrapper over DbConnection implementation.")]
    public static async Task<NpgsqlTransaction> BeginMultiPlaneReadOnlyTransactionAsync(
        this NpgsqlConnection connection,
        IMultiPlaneContext? context,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var tx = await ((DbConnection)connection).BeginMultiPlaneReadOnlyTransactionAsync(
            context,
            isolationLevel,
            options,
            cancellationToken).ConfigureAwait(false);
        return (NpgsqlTransaction)tx;
    }

    private static async Task<DbTransaction> BeginTransactionInternalAsync(
        DbConnection connection,
        IMultiPlaneContext? context,
        IsolationLevel isolationLevel,
        bool readOnly,
        PostgreSqlMultiPlaneRlsOptions? options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        var transaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
        try
        {
            await ApplyInternalAsync(
                connection,
                transaction,
                context,
                explicitTenantId: null,
                explicitCompanyId: null,
                readOnly: readOnly,
                options: options,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return transaction;
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Preserve original exception if underlying connection died during rollback
            }
            finally
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern", Justification = "Session variable names are strictly validated via SafeIdentifierRegex and timeout integers use InvariantCulture; all runtime context values are parameterized.")]
    private static async Task ApplyInternalAsync(
        DbConnection connection,
        DbTransaction transaction,
        IMultiPlaneContext? context,
        Guid? explicitTenantId,
        Guid? explicitCompanyId,
        bool readOnly,
        PostgreSqlMultiPlaneRlsOptions? options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);

        var opts = options ?? _defaultOptions;
        var wire = MultiPlaneRlsWireContext.Resolve(context, explicitTenantId, explicitCompanyId, opts);

        cancellationToken.ThrowIfCancellationRequested();

        var sql = BuildTransactionInitSql(opts, readOnly);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;

        AddStringParameter(command, "Plane", wire.Plane);
        AddStringParameter(command, "TenantId", wire.TenantId);
        AddStringParameter(command, "CompanyId", wire.CompanyId);
        AddStringParameter(command, "UserId", wire.UserId);
        AddStringParameter(command, "ServicePrincipalId", wire.ServicePrincipalId);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string BuildTransactionInitSql(PostgreSqlMultiPlaneRlsOptions opts, bool readOnly)
    {
        var sb = new StringBuilder(320);

        if (readOnly)
        {
            sb.Append("SET TRANSACTION READ ONLY; ");
        }

        sb.Append("SELECT set_config('").Append(opts.PlaneSessionVariable).Append("', @Plane, true), ")
          .Append("set_config('").Append(opts.TenantSessionVariable).Append("', @TenantId, true), ")
          .Append("set_config('").Append(opts.CompanySessionVariable).Append("', @CompanyId, true), ")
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

        return sb.ToString();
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
