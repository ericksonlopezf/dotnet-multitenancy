// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Defines the contract for propagating multi-tenant and company Row Level Security (RLS) session variables
/// onto active database connections.
/// </summary>
public interface IPostgreSqlTenantSessionContext
{
    /// <summary>
    /// Sets the PostgreSQL session configuration variables for the specified tenant and optional company.
    /// </summary>
    /// <param name="connection">The database connection.</param>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="companyId">The optional company identifier.</param>
    /// <param name="isLocal"><see langword="true"/> to set the variables locally for the current transaction; <see langword="false"/> to set them for the session.</param>
    /// <param name="transaction">The optional active transaction.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) operation.</returns>
    ValueTask SetSessionContextAsync(
        DbConnection connection,
        Guid tenantId,
        Guid? companyId = null,
        bool isLocal = false,
        DbTransaction? transaction = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resets the PostgreSQL session configuration variables to empty strings to prevent context leakage.
    /// </summary>
    /// <param name="connection">The database connection.</param>
    /// <param name="isLocal"><see langword="true"/> for transaction-scoped reset; <see langword="false"/> for session-scoped reset.</param>
    /// <param name="transaction">The optional active transaction.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) operation.</returns>
    ValueTask ResetSessionContextAsync(
        DbConnection connection,
        bool isLocal = false,
        DbTransaction? transaction = null,
        CancellationToken cancellationToken = default);
}
