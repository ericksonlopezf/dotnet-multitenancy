// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Provides PostgreSQL Row Level Security (RLS) integration for multi-tenant data access.
/// Establishes transaction-scoped tenant context using <c>set_config(..., true)</c> so that the
/// session variable is automatically cleared at transaction commit or rollback —
/// protecting against context leakage across connection pool connections.
/// </summary>
/// <remarks>
/// <para>
/// Security model: Transaction-local <c>set_config(..., true)</c> scopes the variable to the current transaction block.
/// When the transaction ends (commit or rollback), PostgreSQL automatically resets the variable.
/// This means a connection returned to the pool cannot carry stale tenant context to the next request.
/// </para>
/// <para>
/// RLS policy requirement: The PostgreSQL RLS policy must reference the session variable set here.
/// Example policy:
/// <code>
/// CREATE POLICY tenant_isolation ON invoices
///   USING (tenant_id = current_setting('app.current_tenant_id', true)::uuid)
///   WITH CHECK (tenant_id = current_setting('app.current_tenant_id', true)::uuid);
/// </code>
/// </para>
/// <para>
/// <see cref="PostgreSqlRlsExtensions"/> does not replace PostgreSQL <c>FORCE ROW LEVEL SECURITY</c> — that must be
/// configured at the database level, with these helpers providing the application-side layer of the defense-in-depth model.
/// </para>
/// </remarks>
public static partial class PostgreSqlRlsExtensions
{
    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)+$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SafeIdentifierRegex();

    /// <summary>
    /// Specifies the default PostgreSQL session configuration variable name used to set the current tenant.
    /// </summary>
    /// <remarks>
    /// Must match the variable name referenced in your RLS policies.
    /// </remarks>
    public const string DefaultTenantSessionVariable = "app.current_tenant_id";

    /// <summary>
    /// Specifies the default PostgreSQL session configuration variable name used to set the current company.
    /// </summary>
    /// <remarks>
    /// Must match the variable name referenced in your dual-tenant RLS policies.
    /// </remarks>
    public const string DefaultCompanySessionVariable = "app.current_company_id";

    /// <summary>
    /// Specifies the default PostgreSQL session configuration variable name used to bypass Row Level Security for platform operations.
    /// </summary>
    public const string DefaultBypassRlsSessionVariable = "app.bypass_rls";

    /// <summary>
    /// Specifies the default PostgreSQL session configuration variable name used to set the current authenticated user identifier.
    /// </summary>
    public const string DefaultUserSessionVariable = "app.current_user_id";

    /// <summary>
    /// Specifies the default PostgreSQL session configuration variable name used to set the current authenticated session identifier.
    /// </summary>
    public const string DefaultSessionIdVariable = "app.current_session_id";

    /// <summary>
    /// Establishes the tenant context for Row Level Security on an open database connection within the provided transaction.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="transaction">The active transaction within which <c>SET LOCAL</c> is executed.</param>
    /// <param name="tenantContext">The resolved tenant context containing the tenant identifier.</param>
    /// <param name="sessionVariable">
    /// The PostgreSQL session variable name. Defaults to <see cref="DefaultTenantSessionVariable"/>.
    /// Must match the variable referenced in RLS policies.
    /// </param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sessionVariable"/> is <see langword="null"/>, empty, or consists only of white-space characters.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in the current context or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern and can lead to SQL injection vulnerabilities", Justification = "Session variable name is strictly validated against namespace-qualified SafeIdentifierRegex; tenant value is bound via DbParameter.")]
    public static async Task SetTenantRlsContextAsync(
        this DbConnection connection,
        DbTransaction transaction,
        ITenantContext tenantContext,
        string sessionVariable = DefaultTenantSessionVariable,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tenantContext);

        if (transaction is null)
        {
            throw new InvalidOperationException(
                "SET LOCAL requires an active transaction. " +
                "RLS context must be set within a transaction to guarantee " +
                "that the variable is automatically cleared on transaction end. " +
                "Call BeginTransactionAsync() before calling SetTenantRlsContextAsync().");
        }

        if (string.IsNullOrWhiteSpace(sessionVariable))
        {
            throw new ArgumentException("Session variable name must not be null or whitespace.", nameof(sessionVariable));
        }

        if (!SafeIdentifierRegex().IsMatch(sessionVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{sessionVariable}'.", nameof(sessionVariable));
        }

        var tenant = tenantContext.RequiredTenant;

        if (tenant.Id.Value == Guid.Empty)
        {
            throw new TenantNotFoundException("Tenant identifier is empty. Cannot establish RLS context.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var tenantIdValue = tenant.Id.Value.ToString();
        var sql = string.Create(CultureInfo.InvariantCulture, $"SELECT set_config('{sessionVariable}', @TenantId, true);");

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;
        AddStringParameter(command, "TenantId", tenantIdValue);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Establishes the tenant context for Row Level Security on an open <see cref="Npgsql.NpgsqlConnection"/> within the provided transaction.
    /// Provides strongly-typed <see cref="Npgsql.NpgsqlConnection"/> support to eliminate ambiguity when multiple database provider packages are referenced.
    /// </summary>
    /// <param name="connection">The open Npgsql database connection.</param>
    /// <param name="transaction">The active Npgsql transaction within which <c>set_config(..., true)</c> is executed.</param>
    /// <param name="tenantContext">The resolved tenant context containing the tenant identifier.</param>
    /// <param name="sessionVariable">The PostgreSQL session variable name (defaults to <see cref="DefaultTenantSessionVariable"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sessionVariable"/> is <see langword="null"/>, empty, or invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in the current context or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    [ExcludeFromCodeCoverage(Justification = "Requires physical PostgreSQL connection for NpgsqlConnection typed operations")]
    public static Task SetTenantRlsContextAsync(
        this Npgsql.NpgsqlConnection connection,
        Npgsql.NpgsqlTransaction transaction,
        ITenantContext tenantContext,
        string sessionVariable = DefaultTenantSessionVariable,
        CancellationToken cancellationToken = default)
    {
        return ((DbConnection)connection).SetTenantRlsContextAsync(transaction, tenantContext, sessionVariable, cancellationToken);
    }

    /// <summary>
    /// Opens a new transaction on the provided PostgreSQL connection and sets the tenant RLS context atomically.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="tenantContext">The resolved tenant context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="sessionVariable">The PostgreSQL session variable name for RLS.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the started transaction with RLS context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sessionVariable"/> is <see langword="null"/>, empty, or invalid.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in <paramref name="tenantContext"/> or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    public static async Task<DbTransaction> BeginTenantTransactionAsync(
        this DbConnection connection,
        ITenantContext tenantContext,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        string sessionVariable = DefaultTenantSessionVariable,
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
        var transaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);

        try
        {
            // Stryker disable once boolean
            await connection.SetTenantRlsContextAsync(transaction, tenantContext, sessionVariable, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // If SET LOCAL fails, roll back and rethrow — don't leave a transaction open without RLS context
            try
            {
                // Stryker disable once boolean
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Ignore rollback exceptions if the connection is already dead, preserving the original exception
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
    /// Opens a new transaction on the provided PostgreSQL connection and sets the tenant RLS context atomically.
    /// Provides strongly-typed NpgsqlConnection support to eliminate ambiguity when multiple database provider packages are referenced.
    /// </summary>
    /// <param name="connection">The Npgsql database connection (opened automatically if not already open).</param>
    /// <param name="tenantContext">The resolved tenant context.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="sessionVariable">The PostgreSQL session variable name for RLS.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the started transaction with RLS context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="tenantContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sessionVariable"/> is <see langword="null"/>, empty, or invalid.</exception>
    /// <exception cref="TenantNotFoundException">No tenant has been resolved in <paramref name="tenantContext"/> or the tenant identifier is empty.</exception>
    /// <exception cref="TenantInactiveException">The resolved tenant is inactive or suspended.</exception>
    [ExcludeFromCodeCoverage(Justification = "Requires physical PostgreSQL connection for NpgsqlConnection typed operations")]
    public static async Task<Npgsql.NpgsqlTransaction> BeginTenantTransactionAsync(
        this Npgsql.NpgsqlConnection connection,
        ITenantContext tenantContext,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        string sessionVariable = DefaultTenantSessionVariable,
        CancellationToken cancellationToken = default)
    {
        var tx = await ((DbConnection)connection).BeginTenantTransactionAsync(tenantContext, isolationLevel, sessionVariable, cancellationToken).ConfigureAwait(false);
        return (Npgsql.NpgsqlTransaction)tx;
    }

    /// <summary>
    /// Establishes the company context for Row Level Security on an open database connection using <c>set_config</c>.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="companyId">The company identifier.</param>
    /// <param name="isLocal"><see langword="true"/> to scope the setting to the current transaction; <see langword="false"/> for session-level scope.</param>
    /// <param name="transaction">The optional active transaction.</param>
    /// <param name="sessionVariable">The PostgreSQL session variable name (defaults to <see cref="DefaultCompanySessionVariable"/>).</param>
    /// <param name="failClosed"><see langword="true"/> to throw <see cref="TenantNotFoundException"/> if <paramref name="companyId"/> is empty; <see langword="false"/> to set empty string.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sessionVariable"/> is invalid.</exception>
    /// <exception cref="TenantNotFoundException"><paramref name="companyId"/> is empty and <paramref name="failClosed"/> is <see langword="true"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="isLocal"/> is <see langword="true"/> and <paramref name="transaction"/> is <see langword="null"/>.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern", Justification = "Session variable name is strictly validated against SafeIdentifierRegex, values are parameterized via DbParameter.")]
    public static async Task SetCompanyRlsContextAsync(
        this DbConnection connection,
        Guid companyId,
        bool isLocal = false,
        DbTransaction? transaction = null,
        string sessionVariable = DefaultCompanySessionVariable,
        bool failClosed = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (string.IsNullOrWhiteSpace(sessionVariable) || !SafeIdentifierRegex().IsMatch(sessionVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{sessionVariable}'.", nameof(sessionVariable));
        }

        if (companyId == Guid.Empty && failClosed)
        {
            throw new TenantNotFoundException("Company identifier is empty. Cannot establish RLS context in fail-closed mode.");
        }

        if (isLocal && transaction is null)
        {
            throw new InvalidOperationException(
                "Transaction-local RLS context (isLocal = true) requires an active DbTransaction.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        var companyValue = companyId != Guid.Empty ? companyId.ToString() : string.Empty;
        var localLiteral = isLocal ? "true" : "false";
        var sql = string.Create(
            CultureInfo.InvariantCulture,
            $"SELECT set_config('{sessionVariable}', @CompanyId, {localLiteral});");

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;
        AddStringParameter(command, "CompanyId", companyValue);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Establishes the company context for Row Level Security on an open NpgsqlConnection using <c>set_config</c>.
    /// Provides strongly-typed NpgsqlConnection support to eliminate ambiguity when multiple database provider packages are referenced.
    /// </summary>
    /// <param name="connection">The Npgsql database connection.</param>
    /// <param name="companyId">The company identifier.</param>
    /// <param name="isLocal"><see langword="true"/> to scope the setting to the current transaction; <see langword="false"/> for session-level scope.</param>
    /// <param name="transaction">The optional active transaction.</param>
    /// <param name="sessionVariable">The PostgreSQL session variable name (defaults to <see cref="DefaultCompanySessionVariable"/>).</param>
    /// <param name="failClosed"><see langword="true"/> to throw <see cref="TenantNotFoundException"/> if <paramref name="companyId"/> is empty; <see langword="false"/> to set empty string.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    [ExcludeFromCodeCoverage(Justification = "Requires physical PostgreSQL connection for NpgsqlConnection typed operations")]
    public static Task SetCompanyRlsContextAsync(
        this Npgsql.NpgsqlConnection connection,
        Guid companyId,
        bool isLocal = false,
        Npgsql.NpgsqlTransaction? transaction = null,
        string sessionVariable = DefaultCompanySessionVariable,
        bool failClosed = true,
        CancellationToken cancellationToken = default)
    {
        return ((DbConnection)connection).SetCompanyRlsContextAsync(
            companyId,
            isLocal,
            transaction,
            sessionVariable,
            failClosed,
            cancellationToken);
    }

    /// <summary>
    /// Establishes the dual-tenant context (Company and Tenant) for Row Level Security on an open database connection in a single roundtrip command.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="companyId">The company identifier.</param>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="isLocal"><see langword="true"/> to scope the variables locally to the current transaction; <see langword="false"/> for session-level scope.</param>
    /// <param name="transaction">The optional active transaction within which <c>set_config</c> is executed.</param>
    /// <param name="companySessionVariable">The PostgreSQL session variable name for company (default: <see cref="DefaultCompanySessionVariable"/>).</param>
    /// <param name="tenantSessionVariable">The PostgreSQL session variable name for tenant (default: <see cref="DefaultTenantSessionVariable"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="companySessionVariable"/> or <paramref name="tenantSessionVariable"/> is invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="isLocal"/> is <see langword="true"/> and <paramref name="transaction"/> is <see langword="null"/>.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern", Justification = "Session variable names are strictly validated against SafeIdentifierRegex, values are parameterized via DbParameter.")]
    public static async Task SetDualTenantContextAsync(
        this DbConnection connection,
        Guid companyId,
        Guid tenantId,
        bool isLocal,
        DbTransaction? transaction = null,
        string companySessionVariable = DefaultCompanySessionVariable,
        string tenantSessionVariable = DefaultTenantSessionVariable,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (string.IsNullOrWhiteSpace(companySessionVariable))
        {
            throw new ArgumentException("Session variable name must not be null or whitespace.", nameof(companySessionVariable));
        }

        if (!SafeIdentifierRegex().IsMatch(companySessionVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{companySessionVariable}'.", nameof(companySessionVariable));
        }

        if (string.IsNullOrWhiteSpace(tenantSessionVariable))
        {
            throw new ArgumentException("Session variable name must not be null or whitespace.", nameof(tenantSessionVariable));
        }

        if (!SafeIdentifierRegex().IsMatch(tenantSessionVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{tenantSessionVariable}'.", nameof(tenantSessionVariable));
        }

        if (isLocal && transaction is null)
        {
            throw new InvalidOperationException(
                "Transaction-local RLS context (isLocal = true) requires an active DbTransaction.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (connection.State != ConnectionState.Open)
        {
            // Stryker disable once boolean
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        var companyValue = companyId != Guid.Empty ? companyId.ToString() : string.Empty;
        var tenantValue = tenantId != Guid.Empty ? tenantId.ToString() : string.Empty;
        var localLiteral = isLocal ? "true" : "false";

        var sql = string.Create(
            CultureInfo.InvariantCulture,
            $"SELECT set_config('{companySessionVariable}', @CompanyId, {localLiteral}), set_config('{tenantSessionVariable}', @TenantId, {localLiteral});");

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;
        AddStringParameter(command, "CompanyId", companyValue);
        AddStringParameter(command, "TenantId", tenantValue);

        // Stryker disable once boolean
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Establishes the dual-tenant context (Company and Tenant) for Row Level Security on an open database connection in a single roundtrip command.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="companyId">The company identifier.</param>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="transaction">The optional active transaction within which <c>set_config</c> is executed.</param>
    /// <param name="companySessionVariable">The PostgreSQL session variable name for company (default: <see cref="DefaultCompanySessionVariable"/>).</param>
    /// <param name="tenantSessionVariable">The PostgreSQL session variable name for tenant (default: <see cref="DefaultTenantSessionVariable"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="companySessionVariable"/> or <paramref name="tenantSessionVariable"/> is invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="transaction"/> is <see langword="null"/>.</exception>
    public static Task SetDualTenantContextAsync(
        this DbConnection connection,
        Guid companyId,
        Guid tenantId,
        DbTransaction? transaction,
        string companySessionVariable = DefaultCompanySessionVariable,
        string tenantSessionVariable = DefaultTenantSessionVariable,
        CancellationToken cancellationToken = default)
    {
        return connection.SetDualTenantContextAsync(
            companyId,
            tenantId,
            isLocal: true,
            transaction: transaction,
            companySessionVariable: companySessionVariable,
            tenantSessionVariable: tenantSessionVariable,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Establishes the dual-tenant context (Company and Tenant) for Row Level Security on an open database connection in a single roundtrip command.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="companyId">The company identifier.</param>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public static Task SetDualTenantContextAsync(
        this DbConnection connection,
        Guid companyId,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        return connection.SetDualTenantContextAsync(companyId, tenantId, (DbTransaction?)null, DefaultCompanySessionVariable, DefaultTenantSessionVariable, cancellationToken);
    }

    /// <summary>
    /// Establishes the dual-tenant context (Company and Tenant) for Row Level Security on an open NpgsqlConnection in a single roundtrip command.
    /// Provides strongly-typed NpgsqlConnection support to eliminate ambiguity when multiple database provider packages are referenced.
    /// </summary>
    /// <param name="connection">The Npgsql database connection.</param>
    /// <param name="companyId">The company identifier.</param>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    [ExcludeFromCodeCoverage(Justification = "Requires physical PostgreSQL connection for NpgsqlConnection typed operations")]
    public static Task SetDualTenantContextAsync(
        this Npgsql.NpgsqlConnection connection,
        Guid companyId,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        return ((DbConnection)connection).SetDualTenantContextAsync(companyId, tenantId, cancellationToken);
    }

    /// <summary>
    /// Establishes the dual-tenant context (Company and Tenant) for Row Level Security on an open NpgsqlConnection within an active NpgsqlTransaction in a single roundtrip command.
    /// Provides strongly-typed NpgsqlConnection support to eliminate ambiguity when multiple database provider packages are referenced.
    /// </summary>
    /// <param name="connection">The Npgsql database connection.</param>
    /// <param name="companyId">The company identifier.</param>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="transaction">The active transaction within which <c>set_config</c> is executed.</param>
    /// <param name="companySessionVariable">The PostgreSQL session variable name for company (default: <see cref="DefaultCompanySessionVariable"/>).</param>
    /// <param name="tenantSessionVariable">The PostgreSQL session variable name for tenant (default: <see cref="DefaultTenantSessionVariable"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    [ExcludeFromCodeCoverage(Justification = "Requires physical PostgreSQL connection for NpgsqlConnection typed operations")]
    public static Task SetDualTenantContextAsync(
        this Npgsql.NpgsqlConnection connection,
        Guid companyId,
        Guid tenantId,
        Npgsql.NpgsqlTransaction? transaction,
        string companySessionVariable = DefaultCompanySessionVariable,
        string tenantSessionVariable = DefaultTenantSessionVariable,
        CancellationToken cancellationToken = default)
    {
        return ((DbConnection)connection).SetDualTenantContextAsync(
            companyId,
            tenantId,
            transaction,
            companySessionVariable,
            tenantSessionVariable,
            cancellationToken);
    }

    /// <summary>
    /// Establishes the dual-tenant context (Company and Tenant) for Row Level Security on an open NpgsqlConnection within an optional NpgsqlTransaction in a single roundtrip command.
    /// Provides strongly-typed NpgsqlConnection support to eliminate ambiguity when multiple database provider packages are referenced.
    /// </summary>
    /// <param name="connection">The Npgsql database connection.</param>
    /// <param name="companyId">The company identifier.</param>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="isLocal"><see langword="true"/> to scope the variables locally to the current transaction; <see langword="false"/> for session-level scope.</param>
    /// <param name="transaction">The optional active transaction within which <c>set_config</c> is executed.</param>
    /// <param name="companySessionVariable">The PostgreSQL session variable name for company (default: <see cref="DefaultCompanySessionVariable"/>).</param>
    /// <param name="tenantSessionVariable">The PostgreSQL session variable name for tenant (default: <see cref="DefaultTenantSessionVariable"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    [ExcludeFromCodeCoverage(Justification = "Requires physical PostgreSQL connection for NpgsqlConnection typed operations")]
    public static Task SetDualTenantContextAsync(
        this Npgsql.NpgsqlConnection connection,
        Guid companyId,
        Guid tenantId,
        bool isLocal,
        Npgsql.NpgsqlTransaction? transaction = null,
        string companySessionVariable = DefaultCompanySessionVariable,
        string tenantSessionVariable = DefaultTenantSessionVariable,
        CancellationToken cancellationToken = default)
    {
        return ((DbConnection)connection).SetDualTenantContextAsync(
            companyId,
            tenantId,
            isLocal,
            transaction,
            companySessionVariable,
            tenantSessionVariable,
            cancellationToken);
    }

    /// <summary>
    /// Opens a new transaction on the provided PostgreSQL connection and sets the dual-tenant RLS context atomically in a single roundtrip.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="companyId">The company identifier.</param>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="companySessionVariable">The PostgreSQL session variable name for company (default: <see cref="DefaultCompanySessionVariable"/>).</param>
    /// <param name="tenantSessionVariable">The PostgreSQL session variable name for tenant (default: <see cref="DefaultTenantSessionVariable"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the started transaction with dual-tenant RLS context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="companySessionVariable"/> or <paramref name="tenantSessionVariable"/> is invalid.</exception>
    /// <exception cref="TenantNotFoundException"><paramref name="companyId"/> or <paramref name="tenantId"/> is <see cref="Guid.Empty"/>.</exception>
    public static async Task<DbTransaction> BeginDualTenantTransactionAsync(
        this DbConnection connection,
        Guid companyId,
        Guid tenantId,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        string companySessionVariable = DefaultCompanySessionVariable,
        string tenantSessionVariable = DefaultTenantSessionVariable,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (companyId == Guid.Empty || tenantId == Guid.Empty)
        {
            throw new TenantNotFoundException("Tenant and Company identifiers must be non-empty when starting a dual-tenant RLS transaction.");
        }

        if (connection.State != ConnectionState.Open)
        {
            // Stryker disable once boolean
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        // Stryker disable once boolean
        var transaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);

        try
        {
            // Stryker disable once boolean
            await connection.SetDualTenantContextAsync(
                companyId,
                tenantId,
                transaction,
                companySessionVariable,
                tenantSessionVariable,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // If setting context fails, roll back and rethrow — don't leave a transaction open without RLS context
            try
            {
                // Stryker disable once boolean
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Ignore rollback exceptions if connection died, preserving the original exception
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
    /// Opens a new transaction on the provided PostgreSQL connection and sets the dual-tenant RLS context atomically in a single roundtrip.
    /// Provides strongly-typed <see cref="Npgsql.NpgsqlConnection"/> support to eliminate ambiguity when multiple database provider packages are referenced.
    /// </summary>
    /// <param name="connection">The Npgsql database connection (opened automatically if not already open).</param>
    /// <param name="companyId">The company identifier.</param>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="isolationLevel">The transaction isolation level (default: <see cref="IsolationLevel.ReadCommitted"/>).</param>
    /// <param name="companySessionVariable">The PostgreSQL session variable name for company (default: <see cref="DefaultCompanySessionVariable"/>).</param>
    /// <param name="tenantSessionVariable">The PostgreSQL session variable name for tenant (default: <see cref="DefaultTenantSessionVariable"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation. The task result contains the started <see cref="Npgsql.NpgsqlTransaction"/> with dual-tenant RLS context applied.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="companySessionVariable"/> or <paramref name="tenantSessionVariable"/> is invalid.</exception>
    /// <exception cref="TenantNotFoundException"><paramref name="companyId"/> or <paramref name="tenantId"/> is <see cref="Guid.Empty"/>.</exception>
    [ExcludeFromCodeCoverage(Justification = "Requires physical PostgreSQL connection for NpgsqlConnection typed operations")]
    public static async Task<Npgsql.NpgsqlTransaction> BeginDualTenantTransactionAsync(
        this Npgsql.NpgsqlConnection connection,
        Guid companyId,
        Guid tenantId,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        string companySessionVariable = DefaultCompanySessionVariable,
        string tenantSessionVariable = DefaultTenantSessionVariable,
        CancellationToken cancellationToken = default)
    {
        var tx = await ((DbConnection)connection).BeginDualTenantTransactionAsync(
            companyId,
            tenantId,
            isolationLevel,
            companySessionVariable,
            tenantSessionVariable,
            cancellationToken).ConfigureAwait(false);
        return (Npgsql.NpgsqlTransaction)tx;
    }

    /// <summary>
    /// Configures the PostgreSQL Row Level Security bypass flag (<c>app.bypass_rls</c>) on the specified connection.
    /// </summary>
    /// <param name="connection">The database connection.</param>
    /// <param name="bypassRls">Whether RLS policies should be bypassed for the current transaction or session.</param>
    /// <param name="transaction">Optional active transaction (when non-null, scopes the GUC to the transaction via <c>is_local = true</c>).</param>
    /// <param name="bypassSessionVariable">The PostgreSQL GUC variable name (defaults to <see cref="DefaultBypassRlsSessionVariable"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="bypassSessionVariable"/> is invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="bypassRls"/> is <see langword="true"/> and <paramref name="transaction"/> is <see langword="null"/>.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern", Justification = "Session variable name is strictly validated against SafeIdentifierRegex.")]
    public static async Task SetRlsBypassContextAsync(
        this DbConnection connection,
        bool bypassRls,
        DbTransaction? transaction = null,
        string bypassSessionVariable = DefaultBypassRlsSessionVariable,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (string.IsNullOrWhiteSpace(bypassSessionVariable) || !SafeIdentifierRegex().IsMatch(bypassSessionVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{bypassSessionVariable}'.", nameof(bypassSessionVariable));
        }

        if (bypassRls && transaction is null)
        {
            throw new InvalidOperationException(
                "Enabling PostgreSQL RLS bypass (bypassRls = true) requires an active DbTransaction so app.bypass_rls = 'true' is strictly transaction-local (is_local = true).");
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        var isLocal = transaction is not null ? "true" : "false";
        var sql = string.Create(
            CultureInfo.InvariantCulture,
            $"SELECT set_config('{bypassSessionVariable}', @BypassRls, {isLocal});");

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;
        AddStringParameter(command, "BypassRls", bypassRls ? "true" : "false");

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Scrubs session-level PostgreSQL Row Level Security GUC variables (<c>app.current_company_id</c>,
    /// <c>app.current_tenant_id</c>, <c>app.bypass_rls</c>, multi-plane, and branch variables) to prevent cross-request connection pool contamination.
    /// </summary>
    /// <param name="connection">The open database connection.</param>
    /// <param name="companySessionVariable">The PostgreSQL session variable name for company.</param>
    /// <param name="tenantSessionVariable">The PostgreSQL session variable name for tenant.</param>
    /// <param name="bypassSessionVariable">The PostgreSQL session variable name for RLS bypass.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">One or more session variable names are invalid.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern", Justification = "Session variable names are strictly validated against SafeIdentifierRegex.")]
    public static async Task ResetRlsSessionContextAsync(
        this DbConnection connection,
        string companySessionVariable = DefaultCompanySessionVariable,
        string tenantSessionVariable = DefaultTenantSessionVariable,
        string bypassSessionVariable = DefaultBypassRlsSessionVariable,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (string.IsNullOrWhiteSpace(companySessionVariable) || !SafeIdentifierRegex().IsMatch(companySessionVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{companySessionVariable}'.", nameof(companySessionVariable));
        }

        if (string.IsNullOrWhiteSpace(tenantSessionVariable) || !SafeIdentifierRegex().IsMatch(tenantSessionVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{tenantSessionVariable}'.", nameof(tenantSessionVariable));
        }

        if (string.IsNullOrWhiteSpace(bypassSessionVariable) || !SafeIdentifierRegex().IsMatch(bypassSessionVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{bypassSessionVariable}'.", nameof(bypassSessionVariable));
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (connection.State != ConnectionState.Open)
        {
            return;
        }

        var sql = string.Create(
            CultureInfo.InvariantCulture,
            $"SELECT set_config('{companySessionVariable}', '', false), set_config('{tenantSessionVariable}', '', false), set_config('{bypassSessionVariable}', 'false', false), set_config('app.current_plane', '', false), set_config('app.current_user_id', '', false), set_config('app.current_session_id', '', false), set_config('app.current_service_principal_id', '', false), set_config('app.current_branch_id', '', false), set_config('app.current_branch_ids', '', false), set_config('app.all_branches_allowed', 'false', false), set_config('app.using_branch_temp_table', 'false', false);");

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Establishes scalar PostgreSQL Row Level Security GUC variables (tenant, user, and session identifiers)
    /// in a single roundtrip using <c>set_config</c>, supporting non-UUID scalar keys such as <c>BIGINT</c> or <c>TEXT</c>.
    /// </summary>
    /// <param name="connection">The database connection (opened automatically if not already open).</param>
    /// <param name="tenantIdValue">The scalar tenant/company identifier string (or <see langword="null"/>/empty to clear).</param>
    /// <param name="userIdValue">Optional scalar authenticated user identifier string.</param>
    /// <param name="sessionIdValue">Optional scalar authenticated session identifier string.</param>
    /// <param name="isLocal"><see langword="true"/> to scope the variables to the current transaction; <see langword="false"/> for session-level scope.</param>
    /// <param name="transaction">Optional active transaction within which <c>set_config</c> is executed.</param>
    /// <param name="tenantSessionVariable">The PostgreSQL GUC variable name for tenant (defaults to <see cref="DefaultTenantSessionVariable"/>).</param>
    /// <param name="userSessionVariable">The PostgreSQL GUC variable name for user (defaults to <see cref="DefaultUserSessionVariable"/>).</param>
    /// <param name="sessionIdVariable">The PostgreSQL GUC variable name for session (defaults to <see cref="DefaultSessionIdVariable"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Any GUC variable name fails <c>SafeIdentifierRegex</c> validation.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="isLocal"/> is <see langword="true"/> and <paramref name="transaction"/> is <see langword="null"/>.</exception>
    [SuppressMessage("Security", "S2077:Formatting SQL queries is an anti-pattern", Justification = "Session variable names are strictly validated against SafeIdentifierRegex, values are parameterized via DbParameter.")]
    public static async Task SetScopedSessionContextAsync(
        this DbConnection connection,
        string? tenantIdValue,
        string? userIdValue = null,
        string? sessionIdValue = null,
        bool isLocal = true,
        DbTransaction? transaction = null,
        string tenantSessionVariable = DefaultTenantSessionVariable,
        string userSessionVariable = DefaultUserSessionVariable,
        string sessionIdVariable = DefaultSessionIdVariable,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (isLocal && transaction is null)
        {
            throw new InvalidOperationException(
                "Transaction-local RLS context (isLocal = true) requires an active DbTransaction.");
        }

        if (string.IsNullOrWhiteSpace(tenantSessionVariable) || !SafeIdentifierRegex().IsMatch(tenantSessionVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{tenantSessionVariable}'.", nameof(tenantSessionVariable));
        }

        if (string.IsNullOrWhiteSpace(userSessionVariable) || !SafeIdentifierRegex().IsMatch(userSessionVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{userSessionVariable}'.", nameof(userSessionVariable));
        }

        if (string.IsNullOrWhiteSpace(sessionIdVariable) || !SafeIdentifierRegex().IsMatch(sessionIdVariable))
        {
            throw new ArgumentException($"Session variable name must be alphanumeric and namespace-qualified (prefix.name). Received: '{sessionIdVariable}'.", nameof(sessionIdVariable));
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        var localLiteral = isLocal ? "true" : "false";
        var sql = string.Create(
            CultureInfo.InvariantCulture,
            $"SELECT set_config('{tenantSessionVariable}', @TenantId, {localLiteral}), set_config('{userSessionVariable}', @UserId, {localLiteral}), set_config('{sessionIdVariable}', @SessionId, {localLiteral});");

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        command.Transaction = transaction;
        AddStringParameter(command, "TenantId", tenantIdValue ?? string.Empty);
        AddStringParameter(command, "UserId", userIdValue ?? string.Empty);
        AddStringParameter(command, "SessionId", sessionIdValue ?? string.Empty);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Establishes scalar PostgreSQL Row Level Security GUC variables (tenant, user, and session identifiers)
    /// on an <see cref="Npgsql.NpgsqlConnection"/> in a single roundtrip using <c>set_config</c>.
    /// </summary>
    /// <param name="connection">The Npgsql database connection.</param>
    /// <param name="tenantIdValue">The scalar tenant/company identifier string (or <see langword="null"/>/empty to clear).</param>
    /// <param name="userIdValue">Optional scalar authenticated user identifier string.</param>
    /// <param name="sessionIdValue">Optional scalar authenticated session identifier string.</param>
    /// <param name="isLocal"><see langword="true"/> to scope the variables to the current transaction; <see langword="false"/> for session-level scope.</param>
    /// <param name="transaction">Optional active Npgsql transaction within which <c>set_config</c> is executed.</param>
    /// <param name="tenantSessionVariable">The PostgreSQL GUC variable name for tenant (defaults to <see cref="DefaultTenantSessionVariable"/>).</param>
    /// <param name="userSessionVariable">The PostgreSQL GUC variable name for user (defaults to <see cref="DefaultUserSessionVariable"/>).</param>
    /// <param name="sessionIdVariable">The PostgreSQL GUC variable name for session (defaults to <see cref="DefaultSessionIdVariable"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    [ExcludeFromCodeCoverage(Justification = "Requires physical PostgreSQL connection for NpgsqlConnection typed operations")]
    public static Task SetScopedSessionContextAsync(
        this Npgsql.NpgsqlConnection connection,
        string? tenantIdValue,
        string? userIdValue = null,
        string? sessionIdValue = null,
        bool isLocal = true,
        Npgsql.NpgsqlTransaction? transaction = null,
        string tenantSessionVariable = DefaultTenantSessionVariable,
        string userSessionVariable = DefaultUserSessionVariable,
        string sessionIdVariable = DefaultSessionIdVariable,
        CancellationToken cancellationToken = default)
    {
        return ((DbConnection)connection).SetScopedSessionContextAsync(
            tenantIdValue,
            userIdValue,
            sessionIdValue,
            isLocal,
            transaction,
            tenantSessionVariable,
            userSessionVariable,
            sessionIdVariable,
            cancellationToken);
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
