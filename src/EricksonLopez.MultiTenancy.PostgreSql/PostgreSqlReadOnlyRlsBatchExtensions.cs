// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Provides single-roundtrip pipelined PostgreSQL read-only Row Level Security (RLS) execution (<c>BEGIN READ ONLY</c> + <c>set_config(..., true)</c> + query + <c>COMMIT</c>).
/// Eliminates multi-roundtrip transaction setup overhead and guarantees <c>COMMIT</c> on normal completion so <c>pg_stat_database.xact_rollback</c> is never polluted.
/// </summary>
public static class PostgreSqlReadOnlyRlsBatchExtensions
{
    private const string _planeParamName = "__el_rls_plane";
    private const string _tenantParamName = "__el_rls_tenant_id";
    private const string _companyParamName = "__el_rls_company_id";
    private const string _userParamName = "__el_rls_user_id";
    private const string _servicePrincipalParamName = "__el_rls_sp_id";

    /// <summary>
    /// Constructs a single-roundtrip pipelined <see cref="NpgsqlBatch"/> containing:
    /// (1) <c>BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY;</c>,
    /// (2) transaction-local <c>SELECT set_config(..., true)</c> for all 5 multi-plane RLS variables and configured timeouts,
    /// (3) the parameterized <paramref name="querySql"/> command, and
    /// (4) <c>COMMIT;</c>.
    /// </summary>
    /// <param name="connection">The target <see cref="NpgsqlConnection"/>.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="querySql">The read-only SQL query to execute.</param>
    /// <param name="configureParameters">Optional callback to populate isolated <see cref="NpgsqlParameterCollection"/> entries for <paramref name="querySql"/>.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>A configured <see cref="NpgsqlBatch"/> ready for single-roundtrip execution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="querySql"/> is <see langword="null"/>, empty, or whitespace, or configured GUC variable names are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> invariants.</exception>
    public static NpgsqlBatch CreateMultiPlaneReadOnlyBatch(
        this NpgsqlConnection connection,
        IMultiPlaneContext? context,
        string querySql,
        Action<NpgsqlParameterCollection>? configureParameters = null,
        PostgreSqlMultiPlaneRlsOptions? options = null) =>
        connection.CreateMultiPlaneReadOnlyBatch(
            context,
            querySql,
            IsolationLevel.ReadCommitted,
            configureParameters,
            options);

    /// <summary>
    /// Constructs a single-roundtrip pipelined <see cref="NpgsqlBatch"/> with an explicit <paramref name="isolationLevel"/>.
    /// </summary>
    /// <param name="connection">The target <see cref="NpgsqlConnection"/>.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="querySql">The read-only SQL query to execute.</param>
    /// <param name="isolationLevel">The PostgreSQL transaction isolation level.</param>
    /// <param name="configureParameters">Optional callback to populate isolated <see cref="NpgsqlParameterCollection"/> entries for <paramref name="querySql"/>.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>A configured <see cref="NpgsqlBatch"/> ready for single-roundtrip execution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="querySql"/> is <see langword="null"/>, empty, or whitespace, or configured GUC variable names are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> invariants.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="isolationLevel"/> is not a supported isolation level.</exception>
    public static NpgsqlBatch CreateMultiPlaneReadOnlyBatch(
        this NpgsqlConnection connection,
        IMultiPlaneContext? context,
        string querySql,
        IsolationLevel isolationLevel,
        Action<NpgsqlParameterCollection>? configureParameters = null,
        PostgreSqlMultiPlaneRlsOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(querySql);

        var queryCommand = new NpgsqlBatchCommand(querySql);
        configureParameters?.Invoke(queryCommand.Parameters);

        return connection.CreateMultiPlaneReadOnlyBatch(context, [queryCommand], isolationLevel, options);
    }

    /// <summary>
    /// Constructs a single-roundtrip pipelined <see cref="NpgsqlBatch"/> wrapping one or more read-only <see cref="NpgsqlBatchCommand"/> instances
    /// between <c>BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY</c> + <c>SELECT set_config(..., true)</c> and <c>COMMIT</c>.
    /// </summary>
    /// <param name="connection">The target <see cref="NpgsqlConnection"/>.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="queryCommands">One or more read-only batch commands to execute inside the read-only RLS transaction.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>A configured <see cref="NpgsqlBatch"/> ready for single-roundtrip execution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="queryCommands"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="queryCommands"/> is empty or contains null/empty entries, or configured GUC variable names are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> invariants.</exception>
    public static NpgsqlBatch CreateMultiPlaneReadOnlyBatch(
        this NpgsqlConnection connection,
        IMultiPlaneContext? context,
        IReadOnlyList<NpgsqlBatchCommand> queryCommands,
        PostgreSqlMultiPlaneRlsOptions? options = null) =>
        connection.CreateMultiPlaneReadOnlyBatch(context, queryCommands, IsolationLevel.ReadCommitted, options);

    /// <summary>
    /// Constructs a single-roundtrip pipelined <see cref="NpgsqlBatch"/> wrapping one or more read-only <see cref="NpgsqlBatchCommand"/> instances
    /// with the specified PostgreSQL <paramref name="isolationLevel"/>.
    /// </summary>
    /// <param name="connection">The target <see cref="NpgsqlConnection"/>.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="queryCommands">One or more read-only batch commands to execute inside the read-only RLS transaction.</param>
    /// <param name="isolationLevel">The PostgreSQL transaction isolation level.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>A configured <see cref="NpgsqlBatch"/> ready for single-roundtrip execution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="queryCommands"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="queryCommands"/> is empty or contains null/empty entries, or configured GUC variable names are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed <see cref="ExecutionPlane"/> invariants.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="isolationLevel"/> is not a supported isolation level.</exception>
    public static NpgsqlBatch CreateMultiPlaneReadOnlyBatch(
        this NpgsqlConnection connection,
        IMultiPlaneContext? context,
        IReadOnlyList<NpgsqlBatchCommand> queryCommands,
        IsolationLevel isolationLevel,
        PostgreSqlMultiPlaneRlsOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(queryCommands);
        if (queryCommands.Count == 0)
        {
            throw new ArgumentException("At least one query batch command must be provided.", nameof(queryCommands));
        }

        var beginSql = GetBeginReadOnlySql(isolationLevel);
        var opts = options ?? MultiPlaneRlsWireContext._defaultOptions;
        var wire = MultiPlaneRlsWireContext.Resolve(context, options: opts);

        var batch = connection.CreateBatch();
        try
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(beginSql));

            var setConfigCmd = BuildPositionalSetConfigBatchCommand(opts, wire);
            batch.BatchCommands.Add(setConfigCmd);

            for (int i = 0; i < queryCommands.Count; i++)
            {
                var cmd = queryCommands[i] ?? throw new ArgumentException("Query batch command entries cannot be null.", nameof(queryCommands));
                if (string.IsNullOrWhiteSpace(cmd.CommandText))
                {
                    throw new ArgumentException("Query batch command SQL text cannot be empty or whitespace.", nameof(queryCommands));
                }

                batch.BatchCommands.Add(cmd);
            }

            batch.BatchCommands.Add(new NpgsqlBatchCommand("COMMIT;"));
            return batch;
        }
        catch
        {
            batch.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Executes a single-roundtrip pipelined <see cref="NpgsqlBatch"/> (<c>BEGIN READ ONLY</c> + <c>set_config(..., true)</c> + <paramref name="querySql"/> + <c>COMMIT</c>)
    /// and materializes the result from the query result set via <paramref name="materializeAsync"/>.
    /// Executes <c>ROLLBACK</c> exclusively if an exception aborts the pipeline mid-flight.
    /// </summary>
    /// <typeparam name="T">The materialized result type.</typeparam>
    /// <param name="connection">The target <see cref="NpgsqlConnection"/>.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="querySql">The read-only SQL query to execute.</param>
    /// <param name="materializeAsync">The delegate that materializes the query result set from <see cref="DbDataReader"/>.</param>
    /// <param name="configureParameters">Optional callback to populate isolated <see cref="NpgsqlParameterCollection"/> entries for <paramref name="querySql"/>.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests during the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the materialized value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="materializeAsync"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="querySql"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed invariants or the batch produced no query result set.</exception>
    public static async Task<T> ExecuteMultiPlaneReadOnlyBatchAsync<T>(
        this NpgsqlConnection connection,
        IMultiPlaneContext? context,
        string querySql,
        Func<DbDataReader, CancellationToken, Task<T>> materializeAsync,
        Action<NpgsqlParameterCollection>? configureParameters = null,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(querySql);
        ArgumentNullException.ThrowIfNull(materializeAsync);

        await using var batch = connection.CreateMultiPlaneReadOnlyBatch(
            context,
            querySql,
            configureParameters,
            options);

        return await ExecutePhysicalNpgsqlBatchAsync(connection, batch, materializeAsync, cancellationToken).ConfigureAwait(false);
    }

    [ExcludeFromCodeCoverage(Justification = "Requires live PostgreSQL server socket for sealed NpgsqlConnection and NpgsqlBatch execution.")]
    private static async Task<T> ExecutePhysicalNpgsqlBatchAsync<T>(
        NpgsqlConnection connection,
        NpgsqlBatch batch,
        Func<DbDataReader, CancellationToken, Task<T>> materializeAsync,
        CancellationToken cancellationToken)
    {
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await using var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var advanced = await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
            if (!advanced)
            {
                throw new InvalidOperationException("Pipelined PostgreSQL RLS read-only batch did not produce a query result set after set_config prologue.");
            }

            return await materializeAsync(reader, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await SafeRollbackAbortedConnectionAsync(connection).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes a Dapper read-only query in a single pipelined PostgreSQL roundtrip
    /// (<c>BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY</c> + <c>SELECT set_config(..., true)</c> + query + <c>COMMIT</c>).
    /// Never issues <c>ROLLBACK</c> on successful reads.
    /// </summary>
    /// <typeparam name="T">The row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the materialized read-only list of rows.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="CommandDefinition.CommandText"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="command"/> carries an ambient transaction or <paramref name="context"/> violates fail-closed invariants.</exception>
    public static Task<IReadOnlyList<T>> QueryMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        PostgreSqlMultiPlaneRlsOptions? options = null) =>
        connection.QueryMultiPlaneReadOnlyAsync<T>(context, command, IsolationLevel.ReadCommitted, options);

    /// <summary>
    /// Executes a Dapper read-only query in a single pipelined PostgreSQL roundtrip under the specified <paramref name="isolationLevel"/>.
    /// </summary>
    /// <typeparam name="T">The row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="isolationLevel">The PostgreSQL transaction isolation level.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>The materialized read-only list of rows.</returns>
    public static async Task<IReadOnlyList<T>> QueryMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        IsolationLevel isolationLevel,
        PostgreSqlMultiPlaneRlsOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureNoAmbientCommandTransaction(command.Transaction);
        ValidateQueryCommandText(command.CommandText);

        var opts = options ?? MultiPlaneRlsWireContext._defaultOptions;
        var wire = MultiPlaneRlsWireContext.Resolve(context, options: opts);
        var compoundSql = BuildCompoundReadOnlySql(opts, command.CommandText, isolationLevel);
        var combinedParams = BuildCombinedDapperParameters(wire, command.Parameters);

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(command.CancellationToken).ConfigureAwait(false);
        }

        try
        {
            using var grid = await connection.QueryMultipleAsync(
                new CommandDefinition(
                    compoundSql,
                    combinedParams,
                    transaction: null,
                    commandTimeout: command.CommandTimeout,
                    commandType: CommandType.Text,
                    flags: command.Flags,
                    cancellationToken: command.CancellationToken)).ConfigureAwait(false);

            await ConsumePrologueResultSetAsync(grid).ConfigureAwait(false);
            var rows = await grid.ReadAsync<T>().ConfigureAwait(false);
            return rows.AsList();
        }
        catch
        {
            await SafeRollbackAbortedConnectionAsync(connection).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes a single-or-default Dapper read-only query in a single pipelined PostgreSQL roundtrip
    /// (<c>BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY</c> + <c>SELECT set_config(..., true)</c> + query + <c>COMMIT</c>).
    /// </summary>
    /// <typeparam name="T">The row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the single row or default value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="CommandDefinition.CommandText"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="command"/> carries an ambient transaction or <paramref name="context"/> violates fail-closed invariants.</exception>
    public static Task<T?> QuerySingleOrDefaultMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        PostgreSqlMultiPlaneRlsOptions? options = null) =>
        connection.QuerySingleOrDefaultMultiPlaneReadOnlyAsync<T>(context, command, IsolationLevel.ReadCommitted, options);

    /// <summary>
    /// Executes a single-or-default Dapper read-only query in a single pipelined PostgreSQL roundtrip under the specified <paramref name="isolationLevel"/>.
    /// </summary>
    /// <typeparam name="T">The row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="isolationLevel">The PostgreSQL transaction isolation level.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>The single row or default value.</returns>
    public static async Task<T?> QuerySingleOrDefaultMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        IsolationLevel isolationLevel,
        PostgreSqlMultiPlaneRlsOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureNoAmbientCommandTransaction(command.Transaction);
        ValidateQueryCommandText(command.CommandText);

        var opts = options ?? MultiPlaneRlsWireContext._defaultOptions;
        var wire = MultiPlaneRlsWireContext.Resolve(context, options: opts);
        var compoundSql = BuildCompoundReadOnlySql(opts, command.CommandText, isolationLevel);
        var combinedParams = BuildCombinedDapperParameters(wire, command.Parameters);

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(command.CancellationToken).ConfigureAwait(false);
        }

        try
        {
            using var grid = await connection.QueryMultipleAsync(
                new CommandDefinition(
                    compoundSql,
                    combinedParams,
                    transaction: null,
                    commandTimeout: command.CommandTimeout,
                    commandType: CommandType.Text,
                    flags: command.Flags,
                    cancellationToken: command.CancellationToken)).ConfigureAwait(false);

            await ConsumePrologueResultSetAsync(grid).ConfigureAwait(false);
            return await grid.ReadSingleOrDefaultAsync<T>().ConfigureAwait(false);
        }
        catch
        {
            await SafeRollbackAbortedConnectionAsync(connection).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes a required single-row Dapper read-only query in a single pipelined PostgreSQL roundtrip
    /// (<c>BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY</c> + <c>SELECT set_config(..., true)</c> + query + <c>COMMIT</c>).
    /// </summary>
    /// <typeparam name="T">The row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the single materialized row.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="CommandDefinition.CommandText"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="command"/> carries an ambient transaction or <paramref name="context"/> violates fail-closed invariants.</exception>
    public static Task<T> QuerySingleMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        PostgreSqlMultiPlaneRlsOptions? options = null) =>
        connection.QuerySingleMultiPlaneReadOnlyAsync<T>(context, command, IsolationLevel.ReadCommitted, options);

    /// <summary>
    /// Executes a required single-row Dapper read-only query in a single pipelined PostgreSQL roundtrip under the specified <paramref name="isolationLevel"/>.
    /// </summary>
    /// <typeparam name="T">The row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="isolationLevel">The PostgreSQL transaction isolation level.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>The single materialized row.</returns>
    public static async Task<T> QuerySingleMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        IsolationLevel isolationLevel,
        PostgreSqlMultiPlaneRlsOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureNoAmbientCommandTransaction(command.Transaction);
        ValidateQueryCommandText(command.CommandText);

        var opts = options ?? MultiPlaneRlsWireContext._defaultOptions;
        var wire = MultiPlaneRlsWireContext.Resolve(context, options: opts);
        var compoundSql = BuildCompoundReadOnlySql(opts, command.CommandText, isolationLevel);
        var combinedParams = BuildCombinedDapperParameters(wire, command.Parameters);

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(command.CancellationToken).ConfigureAwait(false);
        }

        try
        {
            using var grid = await connection.QueryMultipleAsync(
                new CommandDefinition(
                    compoundSql,
                    combinedParams,
                    transaction: null,
                    commandTimeout: command.CommandTimeout,
                    commandType: CommandType.Text,
                    flags: command.Flags,
                    cancellationToken: command.CancellationToken)).ConfigureAwait(false);

            await ConsumePrologueResultSetAsync(grid).ConfigureAwait(false);
            return await grid.ReadSingleAsync<T>().ConfigureAwait(false);
        }
        catch
        {
            await SafeRollbackAbortedConnectionAsync(connection).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes a first-or-default Dapper read-only query in a single pipelined PostgreSQL roundtrip
    /// (<c>BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY</c> + <c>SELECT set_config(..., true)</c> + query + <c>COMMIT</c>).
    /// </summary>
    /// <typeparam name="T">The row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the first row or default value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="CommandDefinition.CommandText"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="command"/> carries an ambient transaction or <paramref name="context"/> violates fail-closed invariants.</exception>
    public static Task<T?> QueryFirstOrDefaultMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        PostgreSqlMultiPlaneRlsOptions? options = null) =>
        connection.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<T>(context, command, IsolationLevel.ReadCommitted, options);

    /// <summary>
    /// Executes a first-or-default Dapper read-only query in a single pipelined PostgreSQL roundtrip under the specified <paramref name="isolationLevel"/>.
    /// </summary>
    /// <typeparam name="T">The row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="isolationLevel">The PostgreSQL transaction isolation level.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>The first row or default value.</returns>
    public static async Task<T?> QueryFirstOrDefaultMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        IsolationLevel isolationLevel,
        PostgreSqlMultiPlaneRlsOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureNoAmbientCommandTransaction(command.Transaction);
        ValidateQueryCommandText(command.CommandText);

        var opts = options ?? MultiPlaneRlsWireContext._defaultOptions;
        var wire = MultiPlaneRlsWireContext.Resolve(context, options: opts);
        var compoundSql = BuildCompoundReadOnlySql(opts, command.CommandText, isolationLevel);
        var combinedParams = BuildCombinedDapperParameters(wire, command.Parameters);

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(command.CancellationToken).ConfigureAwait(false);
        }

        try
        {
            using var grid = await connection.QueryMultipleAsync(
                new CommandDefinition(
                    compoundSql,
                    combinedParams,
                    transaction: null,
                    commandTimeout: command.CommandTimeout,
                    commandType: CommandType.Text,
                    flags: command.Flags,
                    cancellationToken: command.CancellationToken)).ConfigureAwait(false);

            await ConsumePrologueResultSetAsync(grid).ConfigureAwait(false);
            return await grid.ReadFirstOrDefaultAsync<T>().ConfigureAwait(false);
        }
        catch
        {
            await SafeRollbackAbortedConnectionAsync(connection).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes a scalar Dapper read-only query in a single pipelined PostgreSQL roundtrip
    /// (<c>BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY</c> + <c>SELECT set_config(..., true)</c> + query + <c>COMMIT</c>).
    /// </summary>
    /// <typeparam name="T">The scalar result type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the scalar value or default.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="CommandDefinition.CommandText"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="command"/> carries an ambient transaction or <paramref name="context"/> violates fail-closed invariants.</exception>
    public static Task<T?> ExecuteScalarMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        PostgreSqlMultiPlaneRlsOptions? options = null) =>
        connection.QueryFirstOrDefaultMultiPlaneReadOnlyAsync<T>(context, command, IsolationLevel.ReadCommitted, options);

    /// <summary>
    /// Executes BOTH a total-count query and a paged-items query in a SINGLE pipelined PostgreSQL roundtrip
    /// under <c>REPEATABLE READ READ ONLY</c> snapshot isolation so concurrent writes cannot skew <c>TotalCount</c> vs <c>Items</c>.
    /// </summary>
    /// <typeparam name="T">The item row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="countSql">The total-count SQL query.</param>
    /// <param name="itemsSql">The paged items SQL query.</param>
    /// <param name="parameters">Optional Dapper query parameters.</param>
    /// <param name="commandTimeout">Optional command timeout in seconds.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests during the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the snapshot-consistent <see cref="MultiPlaneReadOnlyPageResult{T}"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="countSql"/> or <paramref name="itemsSql"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed invariants.</exception>
    public static Task<MultiPlaneReadOnlyPageResult<T>> QueryPageMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        string countSql,
        string itemsSql,
        object? parameters = null,
        int? commandTimeout = null,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default) =>
        connection.QueryPageMultiPlaneReadOnlyAsync<T>(
            context,
            countSql,
            itemsSql,
            IsolationLevel.RepeatableRead,
            parameters,
            commandTimeout,
            options,
            cancellationToken);

    /// <summary>
    /// Executes BOTH a total-count query and a paged-items query in a SINGLE pipelined PostgreSQL roundtrip under the specified <paramref name="isolationLevel"/>.
    /// </summary>
    /// <typeparam name="T">The item row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="countSql">The total-count SQL query.</param>
    /// <param name="itemsSql">The paged items SQL query.</param>
    /// <param name="isolationLevel">The PostgreSQL transaction isolation level.</param>
    /// <param name="parameters">Optional Dapper query parameters.</param>
    /// <param name="commandTimeout">Optional command timeout in seconds.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous operation.</param>
    /// <returns>The snapshot-consistent page result.</returns>
    public static async Task<MultiPlaneReadOnlyPageResult<T>> QueryPageMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        string countSql,
        string itemsSql,
        IsolationLevel isolationLevel,
        object? parameters = null,
        int? commandTimeout = null,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ValidateQueryCommandText(countSql, nameof(countSql));
        ValidateQueryCommandText(itemsSql, nameof(itemsSql));

        var opts = options ?? MultiPlaneRlsWireContext._defaultOptions;
        var wire = MultiPlaneRlsWireContext.Resolve(context, options: opts);
        var compoundSql = BuildCompoundPagedReadOnlySql(opts, countSql, itemsSql, isolationLevel);
        var combinedParams = BuildCombinedDapperParameters(wire, parameters);

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            using var grid = await connection.QueryMultipleAsync(
                new CommandDefinition(
                    compoundSql,
                    combinedParams,
                    commandTimeout: commandTimeout,
                    commandType: CommandType.Text,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            await ConsumePrologueResultSetAsync(grid).ConfigureAwait(false);
            var totalCount = await grid.ReadSingleAsync<long>().ConfigureAwait(false);
            var items = (await grid.ReadAsync<T>().ConfigureAwait(false)).AsList();
            return new MultiPlaneReadOnlyPageResult<T>(items, totalCount);
        }
        catch
        {
            await SafeRollbackAbortedConnectionAsync(connection).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Executes an asynchronous read-only operation inside a multi-plane RLS read-only transaction and commits cleanly via <c>CommitAsync</c> on success.
    /// Executes <c>RollbackAsync</c> strictly when <paramref name="operation"/> throws an exception.
    /// </summary>
    /// <typeparam name="T">The result type returned by <paramref name="operation"/>.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="operation">The asynchronous read-only operation executed within the initialized RLS transaction.</param>
    /// <param name="isolationLevel">The PostgreSQL transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests during the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the value produced by <paramref name="operation"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="operation"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="context"/> violates fail-closed invariants.</exception>
    public static async Task<T> ExecuteInMultiPlaneReadOnlyTransactionAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        Func<DbConnection, DbTransaction, CancellationToken, Task<T>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(operation);

        await using var transaction = await connection.BeginMultiPlaneReadOnlyTransactionAsync(
            context,
            isolationLevel,
            options,
            cancellationToken).ConfigureAwait(false);

        try
        {
            var result = await operation(connection, transaction, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            return result;
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Preserve original operation exception if underlying socket dropped
            }

            throw;
        }
    }

    /// <summary>
    /// Streams unbuffered rows inside a multi-plane RLS read-only transaction, committing cleanly via <c>CommitAsync</c> upon normal completion or early consumer break,
    /// and rolling back strictly if query execution, cancellation, or an uncaught consumer exception occurs.
    /// </summary>
    /// <typeparam name="T">The row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous stream.</param>
    /// <returns>An asynchronous stream of materialized rows.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="CommandDefinition.CommandText"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="command"/> carries an ambient transaction or <paramref name="context"/> violates fail-closed invariants.</exception>
    public static IAsyncEnumerable<T> StreamMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        CancellationToken cancellationToken = default) =>
        connection.StreamMultiPlaneReadOnlyAsync<T>(
            context,
            command,
            IsolationLevel.ReadCommitted,
            options,
            cancellationToken);

    /// <summary>
    /// Streams unbuffered rows inside a multi-plane RLS read-only transaction under the specified <paramref name="isolationLevel"/>.
    /// </summary>
    /// <typeparam name="T">The row materialization type.</typeparam>
    /// <param name="connection">The target database connection.</param>
    /// <param name="context">The active multi-plane execution context.</param>
    /// <param name="command">The Dapper command definition (must not carry an existing <see cref="CommandDefinition.Transaction"/>).</param>
    /// <param name="isolationLevel">The PostgreSQL transaction isolation level.</param>
    /// <param name="options">Optional multi-plane RLS GUC names, holding gates, and timeouts.</param>
    /// <param name="cancellationToken">A token to cancel the asynchronous stream.</param>
    /// <returns>An asynchronous stream of materialized rows.</returns>
    public static async IAsyncEnumerable<T> StreamMultiPlaneReadOnlyAsync<T>(
        this DbConnection connection,
        IMultiPlaneContext? context,
        CommandDefinition command,
        IsolationLevel isolationLevel,
        PostgreSqlMultiPlaneRlsOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureNoAmbientCommandTransaction(command.Transaction);
        ValidateQueryCommandText(command.CommandText);

        var effectiveToken = cancellationToken.CanBeCanceled ? cancellationToken : command.CancellationToken;
        await using var transaction = await connection.BeginMultiPlaneReadOnlyTransactionAsync(
            context,
            isolationLevel,
            options,
            effectiveToken).ConfigureAwait(false);

        bool faulted = false;
        bool completedAllRows = false;
        var faultedThreadsLock = new Lock();
        var faultedThreads = new HashSet<int>();

        void OnFirstChanceException(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            lock (faultedThreadsLock)
            {
                faultedThreads.Add(Environment.CurrentManagedThreadId);
            }
        }

        IEnumerable<T>? unbufferedReader = null;
        try
        {
            var streamCmd = new CommandDefinition(
                command.CommandText,
                command.Parameters,
                transaction: transaction,
                commandTimeout: command.CommandTimeout,
                commandType: command.CommandType,
                flags: CommandFlags.None,
                cancellationToken: effectiveToken);

            unbufferedReader = await connection.QueryAsync<T>(streamCmd).ConfigureAwait(false);
        }
        catch
        {
            faulted = true;
            await SafeRollbackTransactionAsync(transaction).ConfigureAwait(false);
            throw;
        }

        try
        {
            using var enumerator = unbufferedReader.GetEnumerator();
            while (true)
            {
                T current;
                try
                {
                    if (!enumerator.MoveNext())
                    {
                        completedAllRows = true;
                        break;
                    }

                    current = enumerator.Current;
                }
                catch
                {
                    faulted = true;
                    throw;
                }

                lock (faultedThreadsLock)
                {
                    faultedThreads.Clear();
                }

                AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
                try
                {
                    yield return current;
                }
                finally
                {
                    AppDomain.CurrentDomain.FirstChanceException -= OnFirstChanceException;
                }
            }
        }
        finally
        {
            bool currentThreadFaulted;
            lock (faultedThreadsLock)
            {
                currentThreadFaulted = faultedThreads.Contains(Environment.CurrentManagedThreadId);
            }

            if (!completedAllRows
                && (effectiveToken.IsCancellationRequested || currentThreadFaulted))
            {
                faulted = true;
            }

            if (faulted)
            {
                await SafeRollbackTransactionAsync(transaction).ConfigureAwait(false);
            }
            else
            {
                await CommitOrRollbackAsync(transaction).ConfigureAwait(false);
            }
        }
    }

    private static async ValueTask CommitOrRollbackAsync(DbTransaction transaction)
    {
        try
        {
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            await SafeRollbackTransactionAsync(transaction).ConfigureAwait(false);
            throw;
        }
    }

    private static string GetBeginReadOnlySql(IsolationLevel isolationLevel) =>
        isolationLevel switch
        {
            IsolationLevel.ReadCommitted or IsolationLevel.Unspecified => "BEGIN ISOLATION LEVEL READ COMMITTED READ ONLY;",
            IsolationLevel.RepeatableRead or IsolationLevel.Snapshot => "BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;",
            IsolationLevel.Serializable => "BEGIN ISOLATION LEVEL SERIALIZABLE READ ONLY;",
            IsolationLevel.ReadUncommitted => "BEGIN ISOLATION LEVEL READ UNCOMMITTED READ ONLY;",
            _ => throw new ArgumentOutOfRangeException(nameof(isolationLevel), isolationLevel, "Unsupported PostgreSQL transaction isolation level.")
        };

    private static NpgsqlBatchCommand BuildPositionalSetConfigBatchCommand(
        PostgreSqlMultiPlaneRlsOptions opts,
        MultiPlaneRlsWireContext wire)
    {
        var sb = new StringBuilder(384);
        sb.Append("SELECT set_config('").Append(opts.PlaneSessionVariable).Append("', $1, true), ")
          .Append("set_config('").Append(opts.TenantSessionVariable).Append("', $2, true), ")
          .Append("set_config('").Append(opts.CompanySessionVariable).Append("', $3, true), ")
          .Append("set_config('").Append(opts.UserSessionVariable).Append("', $4, true), ")
          .Append("set_config('").Append(opts.ServicePrincipalSessionVariable).Append("', $5, true)");

        int nextParamIndex = 6;
        string? statementMsText = null;
        if (opts.StatementTimeout > TimeSpan.Zero)
        {
            statementMsText = Math.Max(1L, (long)Math.Ceiling(opts.StatementTimeout.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture);
            sb.Append(", set_config('statement_timeout', $").Append(nextParamIndex.ToString(CultureInfo.InvariantCulture)).Append(", true)");
            nextParamIndex++;
        }

        string? lockMsText = null;
        if (opts.LockTimeout > TimeSpan.Zero)
        {
            lockMsText = Math.Max(1L, (long)Math.Ceiling(opts.LockTimeout.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture);
            sb.Append(", set_config('lock_timeout', $").Append(nextParamIndex.ToString(CultureInfo.InvariantCulture)).Append(", true)");
        }

        sb.Append(';');

        var cmd = new NpgsqlBatchCommand(sb.ToString());
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = wire.Plane });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = wire.TenantId });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = wire.CompanyId });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = wire.UserId });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = wire.ServicePrincipalId });

        if (statementMsText is not null)
        {
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = statementMsText });
        }

        if (lockMsText is not null)
        {
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = lockMsText });
        }

        return cmd;
    }

    internal static string BuildCompoundReadOnlySql(
        PostgreSqlMultiPlaneRlsOptions opts,
        string querySql,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted)
    {
        var trimmedQuery = TrimTrailingSemicolons(querySql);
        var sb = new StringBuilder(trimmedQuery.Length + 480);
        AppendCompoundPrologue(sb, opts, isolationLevel);
        sb.Append('\n').Append(trimmedQuery).Append("\n;\nCOMMIT;");
        return sb.ToString();
    }

    internal static string BuildCompoundPagedReadOnlySql(
        PostgreSqlMultiPlaneRlsOptions opts,
        string countSql,
        string itemsSql,
        IsolationLevel isolationLevel = IsolationLevel.RepeatableRead)
    {
        var trimmedCount = TrimTrailingSemicolons(countSql);
        var trimmedItems = TrimTrailingSemicolons(itemsSql);
        var sb = new StringBuilder(trimmedCount.Length + trimmedItems.Length + 512);
        AppendCompoundPrologue(sb, opts, isolationLevel);
        sb.Append('\n').Append(trimmedCount).Append("\n;\n").Append(trimmedItems).Append("\n;\nCOMMIT;");
        return sb.ToString();
    }

    private static void AppendCompoundPrologue(
        StringBuilder sb,
        PostgreSqlMultiPlaneRlsOptions opts,
        IsolationLevel isolationLevel)
    {
        sb.Append(GetBeginReadOnlySql(isolationLevel)).Append(' ')
          .Append("SELECT set_config('").Append(opts.PlaneSessionVariable).Append("', @").Append(_planeParamName).Append(", true), ")
          .Append("set_config('").Append(opts.TenantSessionVariable).Append("', @").Append(_tenantParamName).Append(", true), ")
          .Append("set_config('").Append(opts.CompanySessionVariable).Append("', @").Append(_companyParamName).Append(", true), ")
          .Append("set_config('").Append(opts.UserSessionVariable).Append("', @").Append(_userParamName).Append(", true), ")
          .Append("set_config('").Append(opts.ServicePrincipalSessionVariable).Append("', @").Append(_servicePrincipalParamName).Append(", true);");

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
    }

    private static void EnsureNoAmbientCommandTransaction(IDbTransaction? transaction)
    {
        if (transaction is not null)
        {
            throw new InvalidOperationException(
                "Pipelined read-only RLS helpers manage their own BEGIN READ ONLY ... COMMIT transaction boundary and cannot accept an existing DbTransaction. Use ApplyMultiPlaneReadOnlyRlsAsync on the outer transaction instead.");
        }
    }

    private static string TrimTrailingSemicolons(string sql)
    {
        var span = sql.AsSpan().TrimEnd();
        while (!span.IsEmpty && span[^1] == ';')
        {
            span = span[..^1].TrimEnd();
        }

        return span.ToString();
    }

    private static DynamicParameters BuildCombinedDapperParameters(MultiPlaneRlsWireContext wire, object? userParameters)
    {
        DynamicParameters combined;
        if (userParameters is null)
        {
            combined = new DynamicParameters();
        }
        else if (userParameters is DynamicParameters existingDynamic)
        {
            combined = new DynamicParameters();
            combined.AddDynamicParams(existingDynamic);
        }
        else
        {
            combined = new DynamicParameters(userParameters);
        }

        combined.Add(_planeParamName, wire.Plane, DbType.String);
        combined.Add(_tenantParamName, wire.TenantId, DbType.String);
        combined.Add(_companyParamName, wire.CompanyId, DbType.String);
        combined.Add(_userParamName, wire.UserId, DbType.String);
        combined.Add(_servicePrincipalParamName, wire.ServicePrincipalId, DbType.String);
        return combined;
    }

    private static async Task ConsumePrologueResultSetAsync(SqlMapper.GridReader grid)
    {
        _ = await grid.ReadAsync<string>(buffered: true).ConfigureAwait(false);
    }

    private static void ValidateQueryCommandText(string? commandText, string paramName = "command")
    {
        if (string.IsNullOrWhiteSpace(commandText))
        {
            throw new ArgumentException("Read-only SQL query text cannot be null, empty, or whitespace.", paramName);
        }
    }

    private static async Task SafeRollbackAbortedConnectionAsync(DbConnection connection)
    {
        try
        {
            if (connection.State == ConnectionState.Open)
            {
                await using var rollbackCmd = connection.CreateCommand();
                rollbackCmd.CommandText = "ROLLBACK;";
                await rollbackCmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
            EvictDriverPoolIfApplicable(connection);
            try
            {
                connection.Close();
            }
            catch
            {
                // Socket already closed or disposed
            }
        }
    }

    internal static void EvictDriverPoolIfApplicable(DbConnection connection)
    {
        try
        {
            if (connection is NpgsqlConnection npgsqlConnection)
            {
                NpgsqlConnection.ClearPool(npgsqlConnection);
            }
        }
        catch
        {
            // Ignore pool eviction errors on disposed or uninitialized connections
        }
    }

    private static async Task SafeRollbackTransactionAsync(DbTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Preserve primary exception if connection died
        }
    }
}
